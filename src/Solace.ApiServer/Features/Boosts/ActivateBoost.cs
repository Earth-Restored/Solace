using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Boosts;

[Handler]
[MapPost("boosts/potions/{itemId}/activate")]
[MapGroup<ApiV1Group>]
internal static partial class ActivateBoost
{
    internal readonly record struct Command(Guid ItemId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();
        var catalog = staticData.Catalog;
        var item = catalog.ItemsCatalog.GetItem(command.ItemId);

        if (item is null || item.BoostInfo is null || item.BoostInfo.Type is not StaticData.Catalog.ItemsCatalogR.Item.BoostInfoType.POTION)
        {
            return TypedResults.BadRequest();
        }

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

        var targetIndex = -1;
        var extendExisting = false;
        var newLevel = item.BoostInfo.Level ?? 0;

        for (var index = 0; index < boosts.ActiveBoosts.Length; index++)
        {
            var existingBoost = boosts.ActiveBoosts[index];
            if (existingBoost is null)
            {
                if (targetIndex is -1)
                {
                    targetIndex = index;
                }

                continue;
            }

            var existingItem = catalog.ItemsCatalog.GetItem(existingBoost.ItemId);
            if (existingItem?.BoostInfo is null || !string.Equals(existingItem.BoostInfo.Name, item.BoostInfo.Name, StringComparison.Ordinal))
            {
                continue;
            }

            var existingLevel = existingItem.BoostInfo.Level ?? 0;
            if (newLevel < existingLevel)
            {
                return TypedResults.Ok(EarthApiResponse.Default);
            }

            targetIndex = index;
            extendExisting = newLevel == existingLevel;
            break;
        }

        if (targetIndex is -1)
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, accountId, command.ItemId, 1, cancellationToken))
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        var duration = TimeSpan.FromMilliseconds(item.BoostInfo.Duration);

        if (extendExisting)
        {
            var existingBoost = boosts.ActiveBoosts[targetIndex];
            Debug.Assert(existingBoost is not null);

            boosts.ActiveBoosts[targetIndex] = existingBoost with { Duration = existingBoost.Duration + duration };
        }
        else
        {
            boosts.ActiveBoosts[targetIndex] = new BoostsEF.ActiveBoost(Guid.NewGuid(), command.ItemId, requestStartedOn, duration);
            if (item.BoostInfo.Effects.Any(effect => effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH))
            {
                profileChanged = true;
            }
        }

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new BoostActivatedEntryEF(accountId, requestStartedOn, command.ItemId), cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.UseBoost, command.ItemId, 1, results, cancellationToken);

        results.Inventory();
        results.Boosts();
        results.Profile(profileChanged);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
