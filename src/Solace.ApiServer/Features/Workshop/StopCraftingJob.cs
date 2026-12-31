using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Rewards = Solace.ApiServer.Utils.Rewards;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("crafting/{slotIndex}/stop")]
[MapGroup<ApiV1Group>]
internal static partial class StopCraftingJob
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<Types.Workshop.CraftingSlot>>, BadRequest>> HandleAsync(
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

        if (craftingSlot.ActiveJob is null)
        {
            var versions = await earthDb.ProfileVersions
                .AsNoTracking()
                .Select(versions => new { versions.Id, versions.Crafting, })
                .FirstAsync(versions => versions.Id == accountId, cancellationToken: cancellationToken);

            return TypedResults.Ok(new EarthApiResponse<Types.Workshop.CraftingSlot>(WorkshopHelpers.CraftingSlotModelToResponse(staticData.Catalog, craftingSlot, requestStartedOn, versions.Crafting)));
        }

        var state = CraftingCalculator.CalculateState(requestStartedOn, craftingSlot.ActiveJob, staticData.Catalog);

        var results = new ResultsEF.Builder();
        var rewards = new Rewards();
        var outputQuantity = state.AvailableRounds * state.Output.Count;
        if (outputQuantity > 0)
        {
            rewards.AddItem(state.Output.Id, outputQuantity);
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        craftingSlot.ActiveJob = null;
        await earthDb.SaveChangesAsync(cancellationToken);

        foreach (var inputItem in state.Input)
        {
            if (inputItem.Instances.Length > 0)
            {
                await InventoryUtils.AddInstanceItemsAsync(earthDb, results, inputItem.Instances.Select(instance => new NonStackableItemInstanceEF(accountId, inputItem.Id, instance.InstanceId, instance.Wear)), cancellationToken);
            }
            else if (inputItem.Count > 0)
            {
                await InventoryUtils.AddStackableItemsAsync(earthDb, results, accountId, inputItem.Id, inputItem.Count, cancellationToken);
            }

            await JournalUtils.AddCollectedItemAsync(earthDb, results, accountId, inputItem.Id, requestStartedOn, 0, cancellationToken);
        }

        results.Crafting();

        await ActivityLogUtils.AddEntryAsync(earthDb, results, accountId, new CraftingCompletedEntryEF(accountId, requestStartedOn, rewards.ToDBRewardsModel()), cancellationToken);
        await rewards.ToRedeemQueryAsync(earthDb, results, objectStore, accountId, requestStartedOn, staticData, challengeService, countCollectedStats: false, cancellationToken: cancellationToken);
        if (outputQuantity > 0)
        {
            await PlayerStatisticsUtils.IncrementAsync(earthDb, accountId, itemsCrafted: outputQuantity, cancellationToken: cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var buildResults = await results.BuildAsync(earthDb, accountId, cancellationToken);

        return TypedResults.Ok(new EarthApiResponse<Types.Workshop.CraftingSlot>(WorkshopHelpers.CraftingSlotModelToResponse(staticData.Catalog, craftingSlot, requestStartedOn, buildResults.Crafting!.Value), new EarthUpdatesResponse(buildResults)));
    }
}
