using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Features.EnvironmentSettings;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Adventures;

[Handler]
[MapPost("adventures/scrolls/{itemId}")]
[MapGroup<ApiV1Group>]
internal static partial class ActivateAdventureScroll
{
    internal readonly record struct Command(Guid ItemId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<ActiveLocation>>, BadRequest, Conflict<ScrollLimitErrorResponse>, NotFound>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        BuildplateInstancesManager buildplateInstancesManager,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var request = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.ActivateScrollRequest, cancellationToken);
        if (request?.Coordinate is null)
        {
            return TypedResults.BadRequest();
        }

        var catalogItem = staticData.Catalog.ItemsCatalog.GetItem(command.ItemId);
        if (catalogItem is null || catalogItem.Type is not StaticData.Catalog.ItemsCatalogR.ItemType.ADVENTURE_SCROLL)
        {
            return TypedResults.BadRequest();
        }

        var rarity = catalogItem.Rarity switch
        {
            StaticData.Catalog.ItemsCatalogR.ItemRarity.COMMON => AdventureRarity.COMMON,
            StaticData.Catalog.ItemsCatalogR.ItemRarity.UNCOMMON => AdventureRarity.UNCOMMON,
            StaticData.Catalog.ItemsCatalogR.ItemRarity.RARE => AdventureRarity.RARE,
            StaticData.Catalog.ItemsCatalogR.ItemRarity.EPIC => AdventureRarity.EPIC,
            StaticData.Catalog.ItemsCatalogR.ItemRarity.LEGENDARY => AdventureRarity.LEGENDARY,
            StaticData.Catalog.ItemsCatalogR.ItemRarity.OOBE => AdventureRarity.OOBE,
            _ => AdventureRarity.COMMON,
        };

        var now = command.HttpContext.GetTimestamp();

        await earthDb.PlayerActiveAdventures
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime <= now)
            .ExecuteDeleteAsync(cancellationToken);

        if (request.ScrollsToDeactivate is { Length: > 0, } toDeactivate)
        {
            var deactivateSet = toDeactivate.ToHashSet();
            var matching = await earthDb.PlayerActiveAdventures
                .AsTracking()
                .Where(activeAdventure => activeAdventure.ProfileId == profileId && deactivateSet.Contains(activeAdventure.Id))
                .ToListAsync(cancellationToken);

            foreach (var scroll in matching)
            {
                var runningInstance = buildplateInstancesManager.FindInstanceByEncounterId(scroll.Id);
                if (runningInstance is not null)
                {
                    _ = buildplateInstancesManager.StopInstanceAsync(runningInstance.InstanceId, CancellationToken.None);
                }
            }

            if (matching.Count > 0)
            {
                earthDb.PlayerActiveAdventures.RemoveRange(matching);
                await earthDb.SaveChangesAsync(cancellationToken);
            }
        }

        var activeCount = await earthDb.PlayerActiveAdventures
            .AsNoTracking()
            .CountAsync(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime > now, cancellationToken);

        if (activeCount >= EnvironmentSettingsDefaults.DefaultCrystalSlotCap)
        {
            return TypedResults.Conflict(new ScrollLimitErrorResponse(
                "ActiveScrollLimitReached",
                $"Maximum active adventure crystal limit ({EnvironmentSettingsDefaults.DefaultCrystalSlotCap}) reached."
            ));
        }

        var candidates = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => encounter.Rarity == rarity)
            .ToListAsync(cancellationToken);

        if (candidates.Count is 0)
        {
            candidates = await earthDb.EncounterBuildplates
                .AsNoTracking()
                .ToListAsync(cancellationToken);
        }

        if (candidates.Count is 0)
        {
            return TypedResults.NotFound();
        }

        var chosen = AdventureHelpers.PickWeighted(candidates);
        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, profileId, command.ItemId, 1, cancellationToken))
        {
            return TypedResults.BadRequest();
        }

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == profileId, cancellationToken);
        await HotbarUtils.LimitToInventoryAsync(earthDb, profileId, hotbar, cancellationToken);

        var durationMinutes = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(rarity);
        var expirationTime = now + TimeSpan.FromMinutes(durationMinutes);
        var tileId = TappablesManager.LocationToTileIdString(request.Coordinate.Latitude, request.Coordinate.Longitude);

        var activeAdventure = new PlayerActiveAdventureEF
        {
            Id = Guid.CreateVersion7(),
            ProfileId = profileId,
            AdventureBuildplateId = chosen.Id,
            CrystalItemId = command.ItemId,
            Rarity = rarity,
            Lat = request.Coordinate.Latitude,
            Lon = request.Coordinate.Longitude,
            TileId = tileId,
            SpawnTime = now,
            ExpirationTime = expirationTime,
        };

        earthDb.PlayerActiveAdventures.Add(activeAdventure);
        await earthDb.SaveChangesAsync(cancellationToken);

        await ActivityLogUtils.AddEntryAsync(earthDb, results, profileId, new AdventureCrystalActivatedEntryEF(profileId, now), cancellationToken);

        var location = new ActiveLocation(
            activeAdventure.Id,
            activeAdventure.TileId,
            new Coordinate((float)activeAdventure.Lat, (float)activeAdventure.Lon),
            TimeFormatter.FormatTime(activeAdventure.SpawnTime),
            TimeFormatter.FormatTime(activeAdventure.ExpirationTime),
            ActiveLocationType.PLAYER_ADVENTURE,
            chosen.MapIcon,
            new ActiveLocationMetadata(Guid.NewGuid(), Rarity.FromAdventure(rarity)),
            null,
            new ActiveLocationEncounterMetadata(
                AdventureHelpers.ToApiEncounterType(chosen.EncounterType),
                activeAdventure.Id,
                chosen.Id,
                ActiveLocationEncounterMetadata.AnchorStateE.OFF,
                "",
                ""
            )
        );

        return TypedResults.Ok(new EarthApiResponse<ActiveLocation>(
            location,
            new EarthUpdatesResponse(await results.BuildAsync(earthDb, profileId, cancellationToken))
        ));
    }
}
