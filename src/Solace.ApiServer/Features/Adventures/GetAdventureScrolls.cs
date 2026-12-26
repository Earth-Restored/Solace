using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Adventures;

[Handler]
[MapGet("adventures/scrolls")]
[MapGroup<ApiV1Group>]
internal static partial class GetAdventureScrolls
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<ActiveLocation[]>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var now = query.HttpContext.GetTimestamp();

        await earthDb.PlayerActiveAdventures
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime <= now)
            .ExecuteDeleteAsync(cancellationToken);

        var active = await earthDb.PlayerActiveAdventures
            .AsNoTracking()
            .Where(activeAdventure => activeAdventure.ProfileId == profileId && activeAdventure.ExpirationTime > now)
            .OrderBy(activeAdventure => activeAdventure.SpawnTime)
            .ToListAsync(cancellationToken);

        if (active.Count is 0)
        {
            return TypedResults.Ok(new EarthApiResponse<ActiveLocation[]>([]));
        }

        var buildplateIds = active.Select(activeAdventure => activeAdventure.AdventureBuildplateId).Distinct().ToHashSet();
        var buildplates = await earthDb.EncounterBuildplates
            .AsNoTracking()
            .Where(encounter => buildplateIds.Contains(encounter.Id))
            .ToDictionaryAsync(encounter => encounter.Id, cancellationToken);

        var locations = active
            .Select(row =>
            {
                buildplates.TryGetValue(row.AdventureBuildplateId, out var buildplate);
                var icon = buildplate?.MapIcon ?? AdventuresConfig.GetDefaultMapIcon(row.Rarity);
                var encounterType = buildplate is not null
                    ? AdventureHelpers.ToApiEncounterType(buildplate.EncounterType)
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
}
