using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapGet("player/utilityBlocks")]
[MapGroup<ApiV1Group>]
internal static partial class GetUtilityBlocks
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<UtilityBlocksResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = query.HttpContext.GetTimestamp();
        var catalog = staticData.Catalog;

        var craftingSlots = await earthDb.CraftingSlots
            .AsNoTracking()
            .FirstAsync(craftingSlots => craftingSlots.Id == accountId, cancellationToken: cancellationToken);

        var smeltingSlots = await earthDb.SmeltingSlots
            .AsNoTracking()
            .FirstAsync(smeltingSlots => smeltingSlots.Id == accountId, cancellationToken: cancellationToken);

        var versions = await earthDb.ProfileVersions
            .AsNoTracking()
            .Select(versions => new { versions.Id, versions.Crafting, versions.Smelting, })
            .FirstAsync(versions => versions.Id == accountId, cancellationToken: cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<UtilityBlocksResponse>(new(
            new(
                WorkshopHelpers.CraftingSlotModelToResponseIncludingLocked(catalog, craftingSlots.Slots[0], requestStartedOn, versions.Crafting, 1),
                WorkshopHelpers.CraftingSlotModelToResponseIncludingLocked(catalog, craftingSlots.Slots[1], requestStartedOn, versions.Crafting, 2),
                WorkshopHelpers.CraftingSlotModelToResponseIncludingLocked(catalog, craftingSlots.Slots[2], requestStartedOn, versions.Crafting, 3)
            ),
            new(
                WorkshopHelpers.SmeltingSlotModelToResponseIncludingLocked(catalog, smeltingSlots.Slots[0], requestStartedOn, versions.Smelting, 1),
                WorkshopHelpers.SmeltingSlotModelToResponseIncludingLocked(catalog, smeltingSlots.Slots[1], requestStartedOn, versions.Smelting, 2),
                WorkshopHelpers.SmeltingSlotModelToResponseIncludingLocked(catalog, smeltingSlots.Slots[2], requestStartedOn, versions.Smelting, 3)
            )
        )));
    }
}
