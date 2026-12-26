using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("crafting/{slotIndex}/unlock")]
[MapGroup<ApiV1Group>]
internal static partial class UnlockCraftingSlot
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<object>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId) || command.SlotIndex is < 1 or > 3)
        {
            return TypedResults.BadRequest();
        }

        var expectedPurchasePrice = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.ExpectedPurchasePriceR, cancellationToken);
        if (expectedPurchasePrice is null || expectedPurchasePrice.ExpectedPurchasePrice < 0)
        {
            return TypedResults.BadRequest();
        }

        var craftingSlots = await earthDb.CraftingSlots
            .AsTracking()
            .FirstAsync(craftingSlots => craftingSlots.Id == accountId, cancellationToken: cancellationToken);

        var profile = await earthDb.Profiles
            .AsTracking()
            .FirstAsync(profile => profile.Id == accountId, cancellationToken: cancellationToken);

        var craftingSlot = craftingSlots.Slots[command.SlotIndex - 1];

        if (!craftingSlot.Locked)
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        var unlockPrice = CraftingCalculator.CalculateUnlockPrice(command.SlotIndex);

        if (expectedPurchasePrice.ExpectedPurchasePrice != unlockPrice)
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        if (!profile.Rubies.Spend(unlockPrice))
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        craftingSlot.Locked = false;

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Crafting()
            .Profile();

        return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
