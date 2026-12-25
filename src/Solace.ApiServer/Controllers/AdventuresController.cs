using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}/adventures")]
internal sealed class AdventuresController : SolaceControllerBase
{
    private readonly EarthDbContext _earthDb;
    private readonly StaticDataProvider _staticData;
    private readonly BuildplateInstancesManager _buildplateInstancesManager;

    public AdventuresController(EarthDbContext earthDb, StaticDataProvider staticData, BuildplateInstancesManager buildplateInstancesManager)
    {
        _earthDb = earthDb;
        _staticData = staticData;
        _buildplateInstancesManager = buildplateInstancesManager;
    }

    internal sealed record ActivateScrollRequest(
        Coordinate Coordinate,
        Guid? InstanceId = null,
        Guid[]? ScrollsToDeactivate = null
    );

    internal sealed record ScrollLimitErrorResponse(
        string ErrorCode,
        string Message
    );

    [HttpGet("scrolls")]
    public async Task<Results<Ok<EarthApiResponse<ActiveLocation[]>>, BadRequest>> GetScrolls(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var now = HttpContext.GetTimestamp();

        await _earthDb.PlayerActiveAdventures
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var active = await _earthDb.PlayerActiveAdventures
            .AsNoTracking()
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime > now)
            .OrderBy(activeAdventure => activeAdventure.SpawnTime)
            .ToListAsync(cancellationToken);

        if (active.Count is 0)
        {
            return TypedResults.Ok(new EarthApiResponse<ActiveLocation[]>([]));
        }

        var buildplateIds = active.Select(activeAdventure => activeAdventure.AdventureBuildplateId).Distinct().ToHashSet();
        var buildplates = await _earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => buildplateIds.Contains(encounter.Id))
            .ToDictionaryAsync(encounter => encounter.Id, cancellationToken);

        var locations = active
            .Select(row =>
            {
                buildplates.TryGetValue(row.AdventureBuildplateId, out var buildplate);
                var icon = buildplate?.MapIcon ?? AdventuresConfig.GetDefaultMapIcon(row.Rarity);
                var encounterType = buildplate is not null
                    ? ToApiEncounterType(buildplate.EncounterType)
                    : ActiveLocationEncounterMetadata.EncounterTypeE.SHORT_8X8_HOSTILE;

                return new ActiveLocation(
                    row.Id,
                    row.TileId,
                    new Coordinate((float)row.Lat, (float)row.Lon),
                    TimeFormatter.FormatTime(row.SpawnTime),
                    TimeFormatter.FormatTime(row.ExpirationTime),
                    ActiveLocationType.PLAYER_ADVENTURE,
                    icon,
                    new ActiveLocationMetadata(Guid.NewGuid(), Rarity.FromAdventure(row.Rarity)),
                    null,
                    new ActiveLocationEncounterMetadata(
                        encounterType,
                        row.Id,
                        row.AdventureBuildplateId,
                        ActiveLocationEncounterMetadata.AnchorStateE.OFF,
                        "",
                        ""
                    )
                );
            })
            .ToArray();

        return TypedResults.Ok(new EarthApiResponse<ActiveLocation[]>(locations));
    }

    [HttpPost("scrolls/{itemId}")]
    public async Task<Results<Ok<EarthApiResponse<ActiveLocation>>, BadRequest, Conflict<ScrollLimitErrorResponse>, NotFound>> ActivateScroll(Guid itemId, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var request = await Request.Body.AsJsonAsync(AppJsonContext.Default.ActivateScrollRequest, cancellationToken);
        if (request?.Coordinate is null)
        {
            return TypedResults.BadRequest();
        }

        var catalogItem = _staticData.Catalog.ItemsCatalog.GetItem(itemId);
        if (catalogItem is null || catalogItem.Type is not Catalog.ItemsCatalogR.ItemType.ADVENTURE_SCROLL)
        {
            return TypedResults.BadRequest();
        }

        var rarity = catalogItem.Rarity switch
        {
            Catalog.ItemsCatalogR.ItemRarity.COMMON => AdventureRarity.COMMON,
            Catalog.ItemsCatalogR.ItemRarity.UNCOMMON => AdventureRarity.UNCOMMON,
            Catalog.ItemsCatalogR.ItemRarity.RARE => AdventureRarity.RARE,
            Catalog.ItemsCatalogR.ItemRarity.EPIC => AdventureRarity.EPIC,
            Catalog.ItemsCatalogR.ItemRarity.LEGENDARY => AdventureRarity.LEGENDARY,
            Catalog.ItemsCatalogR.ItemRarity.OOBE => AdventureRarity.OOBE,
            _ => AdventureRarity.COMMON,
        };

        var now = HttpContext.GetTimestamp();

        await _earthDb.PlayerActiveAdventures
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime <= now)
            .ExecuteDeleteAsync(cancellationToken);

        if (request.ScrollsToDeactivate is { Length: > 0, } toDeactivate)
        {
            var deactivateSet = toDeactivate.ToHashSet();
            var matching = await _earthDb.PlayerActiveAdventures
                .AsTracking()
                .Where(activeAdventure => activeAdventure.ProfileId == profileId && deactivateSet.Contains(activeAdventure.Id))
                .ToListAsync(cancellationToken);

            foreach (var scroll in matching)
            {
                var runningInstance = _buildplateInstancesManager.FindInstanceByEncounterId(scroll.Id);
                if (runningInstance is not null)
                {
                    _ = _buildplateInstancesManager.StopInstanceAsync(runningInstance.InstanceId, CancellationToken.None);
                }
            }

            if (matching.Count > 0)
            {
                _earthDb.PlayerActiveAdventures.RemoveRange(matching);
                await _earthDb.SaveChangesAsync(cancellationToken);
            }
        }

        var activeCount = await _earthDb.PlayerActiveAdventures
            .AsNoTracking()
            .CountAsync(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime > now, cancellationToken);

        if (activeCount >= EnvironmentSettingsController.DefaultCrystalSlotCap)
        {
            return TypedResults.Conflict(new ScrollLimitErrorResponse(
                "ActiveScrollLimitReached",
                $"Maximum active adventure crystal limit ({EnvironmentSettingsController.DefaultCrystalSlotCap}) reached."
            ));
        }

        var candidates = await _earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => encounter.Rarity == rarity)
            .ToListAsync(cancellationToken);

        if (candidates.Count is 0)
        {
            candidates = await _earthDb.EncounterBuildplates
                .AsNoTracking()
                .ToListAsync(cancellationToken);
        }

        if (candidates.Count is 0)
        {
            return TypedResults.NotFound();
        }

        var chosen = PickWeighted(candidates);
        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(_earthDb, results, profileId, itemId, 1, cancellationToken))
        {
            return TypedResults.BadRequest();
        }

        var hotbar = await _earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == profileId, cancellationToken);
        await HotbarUtils.LimitToInventoryAsync(_earthDb, profileId, hotbar, cancellationToken);

        var durationMinutes = EnvironmentSettingsController.GetCrystalDurationMinutes(rarity);
        var expirationTime = now + TimeSpan.FromMinutes(durationMinutes);
        var tileId = TappablesManager.LocationToTileIdString(request.Coordinate.Latitude, request.Coordinate.Longitude);

        var activeAdventure = new PlayerActiveAdventureEF
        {
            Id = Guid.CreateVersion7(),
            ProfileId = profileId,
            AdventureBuildplateId = chosen.Id,
            CrystalItemId = itemId,
            Rarity = rarity,
            Lat = request.Coordinate.Latitude,
            Lon = request.Coordinate.Longitude,
            TileId = tileId,
            SpawnTime = now,
            ExpirationTime = expirationTime,
        };

        _earthDb.PlayerActiveAdventures.Add(activeAdventure);
        await _earthDb.SaveChangesAsync(cancellationToken);

        await ActivityLogUtils.AddEntryAsync(_earthDb, results, profileId, new AdventureCrystalActivatedEntryEF(profileId, now), cancellationToken);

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
                ToApiEncounterType(chosen.EncounterType),
                activeAdventure.Id,
                chosen.Id,
                ActiveLocationEncounterMetadata.AnchorStateE.OFF,
                "",
                ""
            )
        );

        return TypedResults.Ok(new EarthApiResponse<ActiveLocation>(
            location,
            new EarthUpdatesResponse(await results.BuildAsync(_earthDb, profileId, cancellationToken))
        ));
    }

    private static Db.Earth.Models.Global.EncounterBuildplateEF PickWeighted(List<Db.Earth.Models.Global.EncounterBuildplateEF> candidates)
    {
        var totalWeight = candidates.Sum(candidate => int.Max(1, candidate.Weight));
        var roll = Random.Shared.Next(0, totalWeight);
        var cumulative = 0;
        foreach (var candidate in candidates)
        {
            cumulative += int.Max(1, candidate.Weight);

            if (roll < cumulative)
            {
                return candidate;
            }
        }

        return candidates[^1];
    }

    private static ActiveLocationEncounterMetadata.EncounterTypeE ToApiEncounterType(AdventureEncounterType encounterType)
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
}
