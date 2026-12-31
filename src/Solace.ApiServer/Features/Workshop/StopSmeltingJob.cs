using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Rewards = Solace.ApiServer.Utils.Rewards;
using SmeltingCalculator = Solace.ApiServer.Utils.SmeltingCalculator;
using SmeltingSlotEF = Solace.Db.Earth.Models.Player.Workshop.SmeltingSlotEF;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("smelting/{slotIndex}/stop")]
[MapGroup<ApiV1Group>]
internal static partial class StopSmeltingJob
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<Types.Workshop.SmeltingSlot>>, BadRequest>> HandleAsync(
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

        if (smeltingSlot.ActiveJob is null)
        {
            var versions = await earthDb.ProfileVersions
                .AsNoTracking()
                .Select(versions => new { versions.Id, versions.Smelting, })
                .FirstAsync(versions => versions.Id == accountId, cancellationToken: cancellationToken);

            return TypedResults.Ok(new EarthApiResponse<Types.Workshop.SmeltingSlot>(WorkshopHelpers.SmeltingSlotModelToResponse(staticData.Catalog, smeltingSlot, requestStartedOn, versions.Smelting)));
        }

        var state = SmeltingCalculator.CalculateState(requestStartedOn, smeltingSlot.ActiveJob, smeltingSlot.Burning, staticData.Catalog);

        var results = new ResultsEF.Builder();
        var rewards = new Rewards();
        var outputQuantity = state.AvailableRounds * state.Output.Count;
        if (outputQuantity > 0)
        {
            rewards.AddItem(state.Output.Id, outputQuantity);
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        smeltingSlot.ActiveJob = null;
        if (state.RemainingHeat > 0)
        {
            smeltingSlot.Burning = new SmeltingSlotEF.BurningR(state.CurrentBurningFuel, state.RemainingHeat);
        }
        else
        {
            smeltingSlot.Burning = null;
        }

        await earthDb.SaveChangesAsync(cancellationToken);

        if (state.Input.Instances.Length > 0)
        {
            await InventoryUtils.AddInstanceItemsAsync(earthDb, results, state.Input.Instances.Select(instance => new NonStackableItemInstanceEF(accountId, state.Input.Id, instance.InstanceId, instance.Wear)), cancellationToken);
        }
        else if (state.Input.Count > 0)
        {
            await InventoryUtils.AddStackableItemsAsync(earthDb, results, accountId, state.Input.Id, state.Input.Count, cancellationToken);
        }

        await JournalUtils.AddCollectedItemAsync(earthDb, results, accountId, state.Input.Id, requestStartedOn, 0, cancellationToken);

        if (state.RemainingAddedFuel is not null)
        {
            if (state.RemainingAddedFuel.Item.Instances.Length > 0)
            {
                await InventoryUtils.AddInstanceItemsAsync(earthDb, results, state.RemainingAddedFuel.Item.Instances.Select(instance => new NonStackableItemInstanceEF(accountId, state.RemainingAddedFuel.Item.Id, instance.InstanceId, instance.Wear)), cancellationToken);
            }
            else if (state.RemainingAddedFuel.Item.Count > 0)
            {
                await InventoryUtils.AddStackableItemsAsync(earthDb, results, accountId, state.RemainingAddedFuel.Item.Id, state.RemainingAddedFuel.Item.Count, cancellationToken);
            }

            await JournalUtils.AddCollectedItemAsync(earthDb, results, accountId, state.RemainingAddedFuel.Item.Id, requestStartedOn, 0, cancellationToken);
        }

        results.Smelting();

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new SmeltingCompletedEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, accountId, requestStartedOn, staticData, challengeService, countCollectedStats: false, cancellationToken: cancellationToken);
        if (outputQuantity > 0)
        {
            await PlayerStatisticsUtils.IncrementAsync(earthDb, accountId, itemsSmelted: outputQuantity, cancellationToken: cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var buildResults = await results.BuildAsync(earthDb, accountId, cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<Types.Workshop.SmeltingSlot>(WorkshopHelpers.SmeltingSlotModelToResponse(staticData.Catalog, smeltingSlot, requestStartedOn, buildResults.Smelting!.Value), new EarthUpdatesResponse(buildResults)));
    }
}
