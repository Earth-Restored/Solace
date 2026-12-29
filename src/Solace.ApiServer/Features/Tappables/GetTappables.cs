using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Features.Adventures;
using Solace.ApiServer.Types.Common;
using Solace.ApiServer.Types.Tappables;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Tappables;

[Handler]
[MapGet("locations/{lat}/{lon}")]
[MapGroup<ApiV1Group>]
internal static partial class GetTappables
{
    internal readonly record struct Query(double Lat, double Lon, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<TappablesResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        TappablesManager tappablesManager,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        if (!double.IsFinite(query.Lat) || !double.IsFinite(query.Lon) || query.Lat is < -85.05112878 or > 85.05112878 || query.Lon is < -180.0 or > 180.0)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = query.HttpContext.GetTimestamp();

        await tappablesManager.NotifyTileActiveAsync(accountId, query.Lat, query.Lon, cancellationToken);

        var tappables = tappablesManager.GetTappablesAround(query.Lat, query.Lon, 5.0);
        var encounters = tappablesManager.GetEncountersAround(query.Lat, query.Lon, 5.0);

        var redeemedTappables = await earthDb.RedeemedTappables
            .AsNoTracking()
            .Where(redeemedTappable => redeemedTappable.ProfileId == accountId)
            .Select(redeemedTappable => redeemedTappable.TappableId)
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
                        AdventureHelpers.ToApiEncounterType(encounter.EncounterType),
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
}
