using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SmeltingCalculator = Solace.ApiServer.Utils.SmeltingCalculator;
using SmeltingSlotEF = Solace.Db.Earth.Models.Player.Workshop.SmeltingSlotEF;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.StaticData;
using SplitRubies = Solace.ApiServer.Types.Profile.SplitRubies;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("smelting/{slotIndex}/finish")]
[MapGroup<ApiV1Group>]
internal static partial class FinishSmelting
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

        var smeltingSlots = await earthDb.SmeltingSlots
            .AsTracking()
            .FirstAsync(smeltingSlots => smeltingSlots.Id == accountId, cancellationToken: cancellationToken);

        var profile = await earthDb.Profiles
            .AsTracking()
            .FirstAsync(profile => profile.Id == accountId, cancellationToken: cancellationToken);

        var smeltingSlot = smeltingSlots.Slots[command.SlotIndex - 1];

        if (smeltingSlot.ActiveJob is null)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var state = SmeltingCalculator.CalculateState(requestStartedOn, smeltingSlot.ActiveJob, smeltingSlot.Burning, staticData.Catalog);
        if (state.Completed)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var remainingTime = state.TotalCompletionTime - requestStartedOn;
        if (remainingTime < TimeSpan.Zero)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var finishPrice = SmeltingCalculator.CalculateFinishPrice(remainingTime);

        if (expectedPurchasePrice.ExpectedPurchasePrice < finishPrice.Price)
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        if (!profile.Rubies.Spend(finishPrice.Price))
        {
            return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned)));
        }

        var activeJob = smeltingSlot.ActiveJob;
        smeltingSlot.ActiveJob = new SmeltingSlotEF.ActiveSmeltingJob(activeJob.SessionId, activeJob.RecipeId, activeJob.StartTime, activeJob.Input, activeJob.AddedFuel, activeJob.TotalRounds, activeJob.CollectedRounds, true);

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Smelting()
            .Profile();

        return TypedResults.Ok(new EarthApiResponse<SplitRubies>(new SplitRubies(profile.Rubies.Purchased, profile.Rubies.Earned), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
