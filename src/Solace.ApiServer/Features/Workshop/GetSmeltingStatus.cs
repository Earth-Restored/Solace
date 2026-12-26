using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapGet("smelting/{slotIndex}")]
[MapGroup<ApiV1Group>]
internal static partial class GetSmeltingStatus
{
    internal readonly record struct Query(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<Types.Workshop.SmeltingSlot>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId) || query.SlotIndex is < 1 or > 3)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = query.HttpContext.GetTimestamp();

        var smeltingSlots = await earthDb.SmeltingSlots
            .AsNoTracking()
            .FirstAsync(smeltingSlots => smeltingSlots.Id == accountId, cancellationToken: cancellationToken);

        var versions = await earthDb.ProfileVersions
            .AsNoTracking()
            .Select(versions => new { versions.Id, versions.Smelting, })
            .FirstAsync(versions => versions.Id == accountId, cancellationToken: cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<Types.Workshop.SmeltingSlot>(WorkshopHelpers.SmeltingSlotModelToResponseIncludingLocked(staticData.Catalog, smeltingSlots.Slots[query.SlotIndex - 1], requestStartedOn, versions.Smelting, query.SlotIndex)));
    }
}
