using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Tappables;

[Handler]
[MapPost("tappables/{tileIdStr}")]
[MapGroup<ApiV1Group>]
internal static partial class RedeemTappable
{
    internal readonly record struct Command(string TileIdStr, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<RedeemTappableResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        TappablesManager tappablesManager,
        EarthDbContext earthDb,
        ObjectStoreClient objectStore,
        StaticDataProvider staticData,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var tappableRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.TappableRequest, cancellationToken);
        if (tappableRequest is null)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

        if (!TappablesManager.TryParseTileId(command.TileIdStr, out var tileId))
        {
            return TypedResults.BadRequest();
        }

        var tappable = tappablesManager.GetTappableWithId(tappableRequest.Id, tileId);
        if (tappable is null)
        {
            return TypedResults.BadRequest();
        }

        var boosts = await earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var tappableRadiusExtraMeters = 0;
        var experiencePointsGlobalMultiplier = 0;

        Dictionary<Guid, int> experiencePointsPerItemMultiplier = [];
        foreach (var effect in Common.Utils.BoostUtils.GetActiveEffects(boosts, requestStartedOn, staticData.Catalog))
        {
            if (effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.TAPPABLE_RADIUS)
            {
                tappableRadiusExtraMeters += effect.Value;
            }
            else if (effect.Type is Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.ITEM_XP)
            {
                if (effect.ApplicableItemIds is not null && effect.ApplicableItemIds.Length > 0)
                {
                    foreach (var itemId in effect.ApplicableItemIds)
                    {
                        experiencePointsPerItemMultiplier[itemId] = experiencePointsPerItemMultiplier.GetValueOrDefault(itemId) + effect.Value;
                    }
                }
                else
                {
                    experiencePointsGlobalMultiplier += effect.Value;
                }
            }
        }

        if (!TappablesManager.IsTappableValidFor(tappable, requestStartedOn, tappableRequest.PlayerCoordinate.Latitude, tappableRequest.PlayerCoordinate.Longitude, tappableRadiusExtraMeters))
        {
            return TypedResults.BadRequest();
        }

        if (await earthDb.RedeemedTappables.AnyAsync(redeemedTappable => redeemedTappable.ProfileId == accountId && redeemedTappable.TappableId == tappable.Id, cancellationToken))
        {
            return TypedResults.BadRequest();
        }

        var rewards = new Utils.Rewards();

        foreach (var item in tappable.Items)
        {
            rewards.AddItem(item.Id, item.Count);
            var experiencePoints = staticData.Catalog.ItemsCatalog.GetItem(item.Id)!.Experience.Tappable;
            var experiencePointsMultiplier = experiencePointsGlobalMultiplier + experiencePointsPerItemMultiplier.GetValueOrDefault(item.Id);
            if (experiencePointsMultiplier > 0)
            {
                experiencePoints = experiencePoints * (experiencePointsMultiplier + 100) / 100;
            }

            rewards.AddExperiencePoints(experiencePoints * item.Count);
        }

        var rubyDropChance = staticData.TappablesConfig.RubyDropChance;
        if (rubyDropChance >= 100 || (rubyDropChance > 0 && Random.Shared.Next(0, 100) < rubyDropChance))
        {
            rewards.AddRubies(1);
        }

        earthDb.RedeemedTappables.Add(new RedeemedTappableEF
        {
            ProfileId = accountId,
            TappableId = tappable.Id,
            ExpiresAt = tappable.SpawnTime + tappable.ValidFor + TappablesManager.GRACE_PERIOD,
        });
        var results = new ResultsEF.Builder();

        var awardedTappableChallenge = await challengeService.TryAwardTappableChallengeAsync(earthDb, accountId, tappable.Rarity, requestStartedOn, results, cancellationToken);
        if (awardedTappableChallenge is { } awardedChallenge)
        {
            rewards.AddChallenge(awardedChallenge.InstanceId, awardedChallenge.Rarity);
        }

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new TappableEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await PlayerStatisticsUtils.IncrementAsync(earthDb, accountId, tappablesCollected: 1, cancellationToken: cancellationToken);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, accountId, requestStartedOn, staticData, challengeService, cancellationToken: cancellationToken);
        await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.TappableCollected, null, 1, contextMetadata: tappable.Icon, results, cancellationToken);
        foreach (var item in tappable.Items)
        {
            await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.CollectItem, item.Id, item.Count, results, cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<RedeemTappableResponse>(new(
            new Token(
                TokenType.TAPPABLE,
                [with(StringComparer.Ordinal)],
                rewards.ToApiResponse(),
                TokenLifetime.PERSISTENT
            ),
            null
        ), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
