using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;
using Microsoft.EntityFrameworkCore;
using Solace.ObjectStore.Client;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}")]
internal sealed class TappablesController : SolaceControllerBase
{
    private readonly TappablesManager _tappablesManager;
    private readonly BuildplateInstancesManager _buildplateInstancesManager;
    private readonly EarthDbContext _earthDb;
    private readonly ObjectStoreClient _objectStore;
    private readonly StaticDataProvider _staticData;
    private readonly ChallengeService _challengeService;

    public TappablesController(TappablesManager tappablesManager, BuildplateInstancesManager buildplateInstancesManager, EarthDbContext earthDb, ObjectStoreClient objectStore, StaticDataProvider staticData, ChallengeService challengeService)
    {
        _tappablesManager = tappablesManager;
        _buildplateInstancesManager = buildplateInstancesManager;
        _earthDb = earthDb;
        _objectStore = objectStore;
        _staticData = staticData;
        _challengeService = challengeService;
    }

    internal sealed record TappablesResponse(
        IEnumerable<object> KillSwitchedTileIds,
        IEnumerable<ActiveLocation> ActiveLocations
    );

    internal sealed record RedeemTappableResponse(
        Token Token,
        object? Updates
    );

    [HttpGet("locations/{lat}/{lon}")]
    public async Task<Results<Ok<EarthApiResponse<TappablesResponse>>, BadRequest>> GetTappables(double lat, double lon, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = HttpContext.GetTimestamp();

        await _tappablesManager.NotifyTileActiveAsync(accountId, lat, lon, cancellationToken);

        var tappables = _tappablesManager.GetTappablesAround(lat, lon, 5.0);    // TODO: radius
        var encounters = _tappablesManager.GetEncountersAround(lat, lon, 5.0);    // TODO: radius

        var redeemedTappables = await _earthDb.RedeemedTappables
            .AsNoTracking()
            .Where(rt => rt.ProfileId == accountId)
            .Select(rt => rt.TappableId)
            .ToHashSetAsync(cancellationToken);

        var activeLocations = new List<ActiveLocation>(tappables.Count + encounters.Count);

        foreach (var tappable in tappables)
        {
            if (tappable.SpawnTime + tappable.ValidFor > requestStartedOn && !redeemedTappables.Contains(tappable.Id))
            {
                var rarity = Rarity.FromTappable(tappable.Rarity);
                activeLocations.Add(new ActiveLocation(
                    tappable.Id,
                    TappablesManager.LocationToTileIdString(tappable.Lat, tappable.Lon),
                    new Coordinate(tappable.Lat, tappable.Lon),
                    TimeFormatter.FormatTime(tappable.SpawnTime),
                    TimeFormatter.FormatTime(tappable.SpawnTime + tappable.ValidFor),
                    ActiveLocationType.TAPPABLE,
                    tappable.Icon,
                    new ActiveLocationMetadata(Guid.NewGuid(), rarity),
                    new ActiveLocationTappableMetadata(rarity),
                    null
                ));
            }
        }

        foreach (var encounter in encounters)
        {
            if (encounter.SpawnTime + encounter.ValidFor > requestStartedOn)
            {
                activeLocations.Add(new ActiveLocation(
                    encounter.Id,
                    TappablesManager.LocationToTileIdString(encounter.Lat, encounter.Lon),
                    new Coordinate(encounter.Lat, encounter.Lon),
                    TimeFormatter.FormatTime(encounter.SpawnTime),
                    TimeFormatter.FormatTime(encounter.SpawnTime + encounter.ValidFor),
                    ActiveLocationType.ENCOUNTER,
                    encounter.Icon,
                    new ActiveLocationMetadata(Guid.NewGuid(), Rarity.FromEncounter(encounter.Rarity)),
                    null,
                    new ActiveLocationEncounterMetadata(
                        ParseEncounterType(encounter.EncounterType),
                        encounter.Id,
                        encounter.EncounterBuildplateId,
                        ActiveLocationEncounterMetadata.AnchorStateE.OFF,
                        "",
                        ""
                    )
                ));
            }
        }

        return TypedResults.Ok(new EarthApiResponse<TappablesResponse>(new(
            [],
            activeLocations
        )));
    }

    [HttpPost("tappables/{tileIdStr}")]
    public async Task<Results<Ok<EarthApiResponse<RedeemTappableResponse>>, BadRequest>> RedeemTappable(string tileIdStr, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var tappableRequest = await Request.Body.AsJsonAsync(AppJsonContext.Default.TappableRequest, cancellationToken);
        if (tappableRequest is null)
        {
            return TypedResults.BadRequest();
        }

        // request.timestamp
        var requestStartedOn = HttpContext.GetTimestamp();

        if (!TappablesManager.TryParseTileId(tileIdStr, out var tileId))
        {
            return TypedResults.BadRequest();
        }

        var tappable = _tappablesManager.GetTappableWithId(tappableRequest.Id, tileId);
        if (tappable is null)
        {
            return TypedResults.BadRequest();
        }

        var boosts = await _earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var tappableRadiusExtraMeters = 0;
        var experiencePointsGlobalMultiplier = 0;

        Dictionary<Guid, int> experiencePointsPerItemMultiplier = [];
        foreach (var effect in Common.Utils.BoostUtils.GetActiveEffects(boosts, requestStartedOn, _staticData.Catalog))
        {
            if (effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.TAPPABLE_RADIUS)
            {
                tappableRadiusExtraMeters += effect.Value;
            }
            else if (effect.Type is Catalog.ItemsCatalogR.Item.BoostEffectType.ITEM_XP)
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

        if (await _earthDb.RedeemedTappables.AnyAsync(redeemedTappable => redeemedTappable.ProfileId == accountId && redeemedTappable.TappableId == tappable.Id, cancellationToken))
        {
            return TypedResults.BadRequest();
        }

        var rewards = new Utils.Rewards();

        foreach (var item in tappable.Items)
        {
            rewards.AddItem(item.Id, item.Count);
            var experiencePoints = _staticData.Catalog.ItemsCatalog.GetItem(item.Id)!.Experience.Tappable;
            var experiencePointsMultiplier = experiencePointsGlobalMultiplier + experiencePointsPerItemMultiplier.GetValueOrDefault(item.Id);
            if (experiencePointsMultiplier > 0)
            {
                experiencePoints = experiencePoints * (experiencePointsMultiplier + 100) / 100;
            }

            rewards.AddExperiencePoints(experiencePoints * item.Count);
        }

        rewards.AddRubies(1); // TODO

        _earthDb.RedeemedTappables.Add(new RedeemedTappableEF { ProfileId = accountId, TappableId = tappable.Id, ExpiresAt = tappable.SpawnTime + tappable.ValidFor, });
        await _earthDb.SaveChangesAsync(cancellationToken);

        await RedeemedTappableUtils.PruneAsync(_earthDb, requestStartedOn, cancellationToken);

        await _earthDb.SaveChangesAsync(cancellationToken);
        var results = new ResultsEF.Builder();

        var awardedTappableChallenge = await _challengeService.TryAwardTappableChallengeAsync(_earthDb, accountId, tappable.Rarity, requestStartedOn, results, cancellationToken);
        if (awardedTappableChallenge is { } awardedChallenge)
        {
            rewards.AddChallenge(awardedChallenge.InstanceId, awardedChallenge.Rarity);
        }

        await ActivityLogUtils.AddEntryAsync(_earthDb, results, accountId, new TappableEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await rewards.ToRedeemQueryAsync(_earthDb, results, _objectStore, accountId, requestStartedOn, _staticData, _challengeService, cancellationToken: cancellationToken);
        await _challengeService.TrackObjectiveProgressAsync(_earthDb, accountId, ObjectiveTypeEF.TappableCollected, null, 1, contextMetadata: tappable.Icon, results, cancellationToken);
        foreach (var item in tappable.Items)
        {
            await _challengeService.TrackObjectiveProgressAsync(_earthDb, accountId, ObjectiveTypeEF.CollectItem, item.Id, item.Count, results, cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<RedeemTappableResponse>(new(
            new Token(
                TokenType.TAPPABLE,
                [with(StringComparer.Ordinal)],
                rewards.ToApiResponse(),
                TokenLifetime.PERSISTENT
            ),
            null
        ), new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    [HttpPost("multiplayer/encounters/state")]
    public async Task<Results<Ok<EarthApiResponse<Dictionary<Guid, EncounterState>>>, BadRequest>> EncountersState(CancellationToken cancellationToken)
    {
        var requestedIds = await Request.Body.AsJsonAsync(AppJsonContext.Default.DictionaryStringObject, cancellationToken);

        if (requestedIds is null)
        {
            return TypedResults.BadRequest();
        }

        foreach (var entry in requestedIds)
        {
            if (entry.Value is not string and not JsonElement { ValueKind: JsonValueKind.String })
            {
                return TypedResults.BadRequest();
            }

            if (!Guid.TryParse(entry.Key, out _))
            {
                return TypedResults.BadRequest();
            }
        }

        var encounterStates = new Dictionary<Guid, EncounterState>();
        foreach (var (encounterIdStr, _) in requestedIds)
        {
            var encounterId = Guid.Parse(encounterIdStr);
            encounterStates[encounterId] = new EncounterState(
                _buildplateInstancesManager.IsEncounterDirty(encounterId)
                    ? EncounterState.ActiveEncounterStateE.DIRTY
                    : EncounterState.ActiveEncounterStateE.PRISTINE
            );
        }

        return TypedResults.Ok(new EarthApiResponse<Dictionary<Guid, EncounterState>>(encounterStates));
    }

    private static ActiveLocationEncounterMetadata.EncounterTypeE ParseEncounterType(AdventureEncounterType encounterType)
        => encounterType switch
        {
            AdventureEncounterType.NONE => ActiveLocationEncounterMetadata.EncounterTypeE.NONE,
            AdventureEncounterType.SHORT_4X4_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_4X4_PEACEFUL,
            AdventureEncounterType.SHORT_4X4_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_4X4_HOSTILE,
            AdventureEncounterType.SHORT_8X8_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_PEACEFUL,
            AdventureEncounterType.SHORT_8X8_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_HOSTILE,
            AdventureEncounterType.SHORT_16X16_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_16X16_PEACEFUL,
            AdventureEncounterType.SHORT_16X16_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_16X16_HOSTILE,
            AdventureEncounterType.TALL_4X4_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_4X4_PEACEFUL,
            AdventureEncounterType.TALL_4X4_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_4X4_HOSTILE,
            AdventureEncounterType.TALL_8X8_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_8X8_PEACEFUL,
            AdventureEncounterType.TALL_8X8_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_8X8_HOSTILE,
            AdventureEncounterType.TALL_16X16_PEACEFUL => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_16X16_PEACEFUL,
            AdventureEncounterType.TALL_16X16_HOSTILE => ActiveLocationEncounterMetadata.EncounterTypeE.TALL_16X16_HOSTILE,
            _ => ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_HOSTILE,
        };

    internal sealed record TappableRequest(
        Guid Id,
        Coordinate PlayerCoordinate
    );
}
