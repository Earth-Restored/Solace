using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Boost;
using Solace.ApiServer.Utils;
using Solace.Common;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Boosts;

[Handler]
[MapPost("boosts/minifigs/{productId}/{id}/activate")]
[MapGroup<ApiV1Group>]
internal static partial class ActivateMiniFig
{
    internal readonly record struct Command(string ProductId, string Id, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<BoostActivationResult>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        ObjectStoreClient objectStore,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        if (string.IsNullOrWhiteSpace(command.ProductId) || string.IsNullOrWhiteSpace(command.Id) || command.Id.Length > 64)
        {
            return TypedResults.BadRequest();
        }

        var catalog = staticData.Catalog;
        if (!catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(command.ProductId, out var miniFig) || miniFig is null || miniFig.BoostMetadata is null || miniFig.Deprecated)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

        var duration = TimeSpan.Zero;
        if (!string.IsNullOrEmpty(miniFig.BoostMetadata.ActiveDuration) && TimeSpan.TryParse(miniFig.BoostMetadata.ActiveDuration, out var parsedActiveDuration))
        {
            duration = parsedActiveDuration;
        }
        else if (miniFig.BoostMetadata.Effects.FirstOrDefault(effect => !string.IsNullOrEmpty(effect.Duration)) is { } effectWithDuration && TimeSpan.TryParse(effectWithDuration.Duration, out var parsedEffectDuration))
        {
            duration = parsedEffectDuration;
        }

        if (duration <= TimeSpan.Zero)
        {
            return TypedResults.BadRequest();
        }

        var cooldown = !string.IsNullOrEmpty(miniFig.BoostMetadata.Cooldown)
            && TimeSpan.TryParse(miniFig.BoostMetadata.Cooldown, out var parsedCooldown)
            && parsedCooldown > TimeSpan.Zero
            ? parsedCooldown
            : BoostsHelpers.DefaultMiniFigCooldown;

        var boosts = await earthDb.Boosts
            .AsTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var profileHealth = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var profileChanged = false;

        if (BoostsHelpers.PruneBoostsAndUpdateProfile(boosts, ref profileHealth, requestStartedOn, catalog))
        {
            await earthDb.Profiles
                .Where(profile => profile.Id == accountId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

            profileChanged = true;
        }

        const int MaxActiveMiniFigIdsPerProduct = 4;
        if (boosts.MiniFigRecords.TryGetValue(command.ProductId, out var existingProductRecords))
        {
            if (existingProductRecords.TryGetValue(command.Id, out var existingRecord)
                && existingRecord.NextActivation > requestStartedOn)
            {
                return TypedResults.Ok(new EarthApiResponse<BoostActivationResult>(new(null)));
            }

            var activeCooldownCount = existingProductRecords.Count(entry => entry.Value.NextActivation > requestStartedOn);
            if (!existingProductRecords.ContainsKey(command.Id) && activeCooldownCount >= MaxActiveMiniFigIdsPerProduct)
            {
                return TypedResults.Ok(new EarthApiResponse<BoostActivationResult>(new(null)));
            }
        }

        var targetIndex = -1;
        var extendExisting = false;
        var newLevel = miniFig.BoostMetadata.Level ?? 0;

        for (var index = 0; index < boosts.ActiveMiniFigs.Length; index++)
        {
            var existingMiniFigSlot = boosts.ActiveMiniFigs[index];
            if (existingMiniFigSlot is null)
            {
                if (targetIndex is -1)
                {
                    targetIndex = index;
                }

                continue;
            }

            if (!catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(existingMiniFigSlot.ProductId, out var existingMiniFig)
                || existingMiniFig.BoostMetadata is null
                || !string.Equals(existingMiniFig.BoostMetadata.Name, miniFig.BoostMetadata.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var existingLevel = existingMiniFig.BoostMetadata.Level ?? 0;
            if (newLevel < existingLevel)
            {
                return TypedResults.Ok(new EarthApiResponse<BoostActivationResult>(new(null)));
            }

            targetIndex = index;
            extendExisting = newLevel == existingLevel;
            break;
        }

        if (targetIndex is -1)
        {
            return TypedResults.Ok(new EarthApiResponse<BoostActivationResult>(new(null)));
        }

        if (extendExisting)
        {
            var existingMiniFigSlot = boosts.ActiveMiniFigs[targetIndex];
            Debug.Assert(existingMiniFigSlot is not null);

            var maxDuration = TimeSpan.FromTicks(Math.Min(duration.Ticks * 3, TimeSpan.FromHours(24).Ticks));
            var newDuration = existingMiniFigSlot.Duration + duration;
            if (newDuration > maxDuration)
            {
                newDuration = maxDuration;
            }

            boosts.ActiveMiniFigs[targetIndex] = existingMiniFigSlot with { Duration = newDuration };
        }
        else
        {
            boosts.ActiveMiniFigs[targetIndex] = new BoostsEF.ActiveMiniFig(Guid.NewGuid(), command.ProductId, requestStartedOn, duration);
            if (Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(miniFig)?.Effects.Any(effect => effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) is true)
            {
                profileChanged = true;
            }
        }

        var isFirstScanOfType = !boosts.MiniFigRecords.TryGetValue(command.ProductId, out var productRecords) || productRecords.Count is 0;
        if (productRecords is null)
        {
            productRecords = [with(StringComparer.Ordinal)];
            boosts.MiniFigRecords[command.ProductId] = productRecords;
        }

        foreach (var expiredKey in productRecords.Where(entry => entry.Value.NextActivation <= requestStartedOn && !string.Equals(entry.Key, command.Id, StringComparison.Ordinal)).Select(entry => entry.Key).ToList())
        {
            productRecords.Remove(expiredKey);
        }

        productRecords[command.Id] = new BoostsEF.MiniFigRecord(requestStartedOn, requestStartedOn + cooldown);

        var results = new ResultsEF.Builder();

        var itemId = MiniFigIdTranslator.ToGuid(command.ProductId);
        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new BoostMiniActivatedEntryEF(accountId, requestStartedOn, itemId), cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        Types.Common.Rewards? activationRewards = null;
        if (isFirstScanOfType && BoostsHelpers.TryCreateMiniFigRewards(miniFig.Rewards) is { } firstScanRewards)
        {
            await firstScanRewards.ToRedeemQueryAsync(
                earthDb,
                results,
                objectStore,
                accountId,
                requestStartedOn,
                staticData,
                challengeService,
                cancellationToken: cancellationToken);
            activationRewards = firstScanRewards.ToApiResponse();
        }

        await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.UseBoost, itemId, 1, results, cancellationToken);

        results.Boosts();
        results.Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse<BoostActivationResult>(new(activationRewards), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
