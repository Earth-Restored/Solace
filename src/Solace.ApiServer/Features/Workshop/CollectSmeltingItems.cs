using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Rewards = Solace.ApiServer.Utils.Rewards;
using SmeltingCalculator = Solace.ApiServer.Utils.SmeltingCalculator;
using SmeltingSlotEF = Solace.Db.Earth.Models.Player.Workshop.SmeltingSlotEF;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("smelting/{slotIndex}/collectItems")]
[MapGroup<ApiV1Group>]
internal static partial class CollectSmeltingItems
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

        var smeltingSlots = await earthDb.SmeltingSlots
            .AsTracking()
            .FirstAsync(smeltingSlots => smeltingSlots.Id == accountId, cancellationToken: cancellationToken);

        var smeltingSlot = smeltingSlots.Slots[command.SlotIndex - 1];

        var rewards = new Rewards();
        Guid? outputItemId = null;
        var collectedQuantity = 0;
        var usedCharcoalFuel = false;
        if (smeltingSlot.ActiveJob is not null)
        {
            usedCharcoalFuel = smeltingSlot.ActiveJob.AddedFuel?.Item.Id == ChallengeService.CharcoalItemId
                || smeltingSlot.Burning?.Fuel.Item.Id == ChallengeService.CharcoalItemId;

            var state = SmeltingCalculator.CalculateState(requestStartedOn, smeltingSlot.ActiveJob, smeltingSlot.Burning, staticData.Catalog);

            var quantity = state.AvailableRounds * state.Output.Count;
            if (quantity > 0)
            {
                rewards.AddItem(state.Output.Id, quantity);
                outputItemId = state.Output.Id;
                collectedQuantity = quantity;
            }

            if (state.Completed)
            {
                smeltingSlot.ActiveJob = null;
                if (state.RemainingHeat > 0)
                {
                    smeltingSlot.Burning = new SmeltingSlotEF.BurningR(
                        state.CurrentBurningFuel,
                        state.RemainingHeat
                    );
                }
                else
                {
                    smeltingSlot.Burning = null;
                }
            }
            else
            {
                var activeJob = smeltingSlot.ActiveJob;
                smeltingSlot.ActiveJob = new SmeltingSlotEF.ActiveSmeltingJob(activeJob.SessionId, activeJob.RecipeId, activeJob.StartTime, activeJob.Input, activeJob.AddedFuel, activeJob.TotalRounds, activeJob.CollectedRounds + state.AvailableRounds, activeJob.FinishedEarly);
            }
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        var results = new ResultsEF.Builder()
            .Smelting();

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new SmeltingCompletedEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, accountId, requestStartedOn, staticData, challengeService, countCollectedStats: false, cancellationToken: cancellationToken);
        if (collectedQuantity > 0)
        {
            await PlayerStatisticsUtils.IncrementAsync(earthDb, accountId, itemsSmelted: collectedQuantity, cancellationToken: cancellationToken);
            await challengeService.TrackObjectiveProgressAsync(earthDb, accountId, ObjectiveTypeEF.SmeltItem, outputItemId, collectedQuantity, contextMetadata: usedCharcoalFuel ? "fuel:charcoal" : null, results, cancellationToken);
        }

        return TypedResults.Ok(new EarthApiResponse<CollectItemsResponse>(new(
            rewards.ToApiResponse()
        ), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
