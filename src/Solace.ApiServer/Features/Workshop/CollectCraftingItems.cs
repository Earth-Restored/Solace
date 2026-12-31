using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using CraftingSlot = Solace.Db.Earth.Models.Player.Workshop.CraftingSlotEF;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Rewards = Solace.ApiServer.Utils.Rewards;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("crafting/{slotIndex}/collectItems")]
[MapGroup<ApiV1Group>]
internal static partial class CollectCraftingItems
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<CollectItemsResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        ObjectStoreClient objectStore,
        StaticDataProvider staticData,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId) || command.SlotIndex is < 1 or > 3)
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

        var craftingSlots = await earthDb.CraftingSlots
            .AsTracking()
            .FirstAsync(craftingSlots => craftingSlots.Id == accountId, cancellationToken: cancellationToken);

        var craftingSlot = craftingSlots.Slots[command.SlotIndex - 1];

        var rewards = new Rewards();
        Guid? outputItemId = null;
        var collectedQuantity = 0;
        if (craftingSlot.ActiveJob is not null)
        {
            var state = CraftingCalculator.CalculateState(requestStartedOn, craftingSlot.ActiveJob, staticData.Catalog);

            var quantity = state.AvailableRounds * state.Output.Count;
            if (quantity > 0)
            {
                rewards.AddItem(state.Output.Id, quantity);
                outputItemId = state.Output.Id;
                collectedQuantity = quantity;
            }

            if (state.Completed)
            {
                craftingSlot.ActiveJob = null;
            }
            else
            {
                var activeJob = craftingSlot.ActiveJob;
                craftingSlot.ActiveJob = new CraftingSlot.ActiveCraftingJob(activeJob.SessionId, activeJob.RecipeId, activeJob.StartTime, activeJob.Input, activeJob.TotalRounds, activeJob.CollectedRounds + state.AvailableRounds, activeJob.FinishedEarly);
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Crafting();

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new CraftingCompletedEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, accountId, requestStartedOn, staticData, challengeService, countCollectedStats: false, cancellationToken: cancellationToken);
        if (collectedQuantity > 0)
        {
            await PlayerStatisticsUtils.IncrementAsync(earthDb, accountId, itemsCrafted: collectedQuantity, cancellationToken: cancellationToken);
            await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.CraftItem, outputItemId, collectedQuantity, results, cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<CollectItemsResponse>(new(
            rewards.ToApiResponse()
        ), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
