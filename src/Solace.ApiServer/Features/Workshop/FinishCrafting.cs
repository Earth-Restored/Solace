using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using CraftingSlot = Solace.Db.Earth.Models.Player.Workshop.CraftingSlotEF;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.StaticData;
using SplitRubies = Solace.ApiServer.Types.Profile.SplitRubies;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("crafting/{slotIndex}/finish")]
[MapGroup<ApiV1Group>]
internal static partial class FinishCrafting
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<SplitRubies>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId) || command.SlotIndex is < 1 or > 3)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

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

        if (craftingSlot.ActiveJob is null)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var state = CraftingCalculator.CalculateState(requestStartedOn, craftingSlot.ActiveJob, staticData.Catalog);
        if (state.Completed)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var remainingTime = state.TotalCompletionTime - requestStartedOn;
        if (remainingTime < TimeSpan.Zero)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var finishPrice = CraftingCalculator.CalculateFinishPrice(remainingTime);

        if (expectedPurchasePrice.ExpectedPurchasePrice < finishPrice.Price)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        if (!profile.Rubies.Spend(finishPrice.Price))
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var activeJob = craftingSlot.ActiveJob;
        craftingSlot.ActiveJob = new CraftingSlot.ActiveCraftingJob(activeJob.SessionId, activeJob.RecipeId, activeJob.StartTime, activeJob.Input, activeJob.TotalRounds, activeJob.CollectedRounds, true);

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Crafting()
            .Profile();

        return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
