using BurnRate = Solace.ApiServer.Types.Common.BurnRate;
using CraftingCalculator = Solace.ApiServer.Utils.CraftingCalculator;
using CraftingSlot = Solace.Db.Earth.Models.Player.Workshop.CraftingSlotEF;
using OutputItem = Solace.ApiServer.Types.Workshop.OutputItem;
using SmeltingCalculator = Solace.ApiServer.Utils.SmeltingCalculator;
using SmeltingSlotEF = Solace.Db.Earth.Models.Player.Workshop.SmeltingSlotEF;
using State = Solace.ApiServer.Types.Workshop.State;
using TimeFormatter = Solace.ApiServer.Utils.TimeFormatter;
using UnlockPrice = Solace.ApiServer.Types.Workshop.UnlockPrice;

namespace Solace.ApiServer.Features.Workshop;

internal static class WorkshopHelpers
{
    public static Types.Workshop.CraftingSlot CraftingSlotModelToResponseIncludingLocked(Solace.StaticData.Catalog catalog, CraftingSlot craftingSlotModel, DateTimeOffset currentTime, int streamVersion, int slotIndex)
        => craftingSlotModel.Locked
            ? new Types.Workshop.CraftingSlot(null, null, null, null, 0, 0, 0, null, null, State.LOCKED, null, new UnlockPrice(CraftingCalculator.CalculateUnlockPrice(slotIndex), 0), streamVersion)
            : CraftingSlotModelToResponse(catalog, craftingSlotModel, currentTime, streamVersion);

    public static Types.Workshop.CraftingSlot CraftingSlotModelToResponse(Solace.StaticData.Catalog catalog, CraftingSlot craftingSlotModel, DateTimeOffset currentTime, int streamVersion)
    {
        if (craftingSlotModel.Locked)
        {
            throw new ArgumentException($"{nameof(craftingSlotModel)} is locked.", nameof(craftingSlotModel));
        }

        var activeJob = craftingSlotModel.ActiveJob;
        if (activeJob is not null)
        {
            var state = CraftingCalculator.CalculateState(currentTime, activeJob, catalog);
            return new Types.Workshop.CraftingSlot(
                activeJob.SessionId,
                activeJob.RecipeId,
                new OutputItem(state.Output.Id, state.Output.Count),
                [.. activeJob.Input.SelectMany(inputItems => inputItems.Items).Select(item => new Types.Workshop.InputItem(
                    item.Id,
                    item.Count,
                    [.. item.Instances.Select(item => item.InstanceId)]
                ))],
                state.CompletedRounds,
                state.AvailableRounds,
                state.TotalRounds,
                !state.Completed ? TimeFormatter.FormatTime(state.NextCompletionTime) : null,
                !state.Completed ? TimeFormatter.FormatTime(state.TotalCompletionTime) : null,
                state.Completed ? State.COMPLETED : State.ACTIVE,
                null,
                null,
                streamVersion
            );
        }

        return new Types.Workshop.CraftingSlot(null, null, null, null, 0, 0, 0, null, null, State.EMPTY, null, null, streamVersion);
    }

    public static Types.Workshop.SmeltingSlot SmeltingSlotModelToResponseIncludingLocked(Solace.StaticData.Catalog catalog, SmeltingSlotEF smeltingSlotModel, DateTimeOffset currentTime, int streamVersion, int slotIndex)
        => smeltingSlotModel.Locked
            ? new Types.Workshop.SmeltingSlot(null, null, null, null, null, null, 0, 0, 0, null, null, State.LOCKED, null, new UnlockPrice(SmeltingCalculator.CalculateUnlockPrice(slotIndex), 0), streamVersion)
            : SmeltingSlotModelToResponse(catalog, smeltingSlotModel, currentTime, streamVersion);

    public static Types.Workshop.SmeltingSlot SmeltingSlotModelToResponse(Solace.StaticData.Catalog catalog, SmeltingSlotEF smeltingSlotModel, DateTimeOffset currentTime, int streamVersion)
    {
        if (smeltingSlotModel.Locked)
        {
            throw new ArgumentException($"{nameof(smeltingSlotModel)} is locked.", nameof(smeltingSlotModel));
        }

        var activeJob = smeltingSlotModel.ActiveJob;
        if (activeJob is not null)
        {
            var state = SmeltingCalculator.CalculateState(currentTime, activeJob, smeltingSlotModel.Burning, catalog);

            Types.Workshop.SmeltingSlot.FuelR? fuel;
            if (state.RemainingAddedFuel is not null && state.RemainingAddedFuel.Item.Count > 0)
            {
                fuel = new Types.Workshop.SmeltingSlot.FuelR(
                    new BurnRate((int)state.RemainingAddedFuel.BurnDuration.TotalMilliseconds, state.RemainingAddedFuel.HeatPerSecond),
                    state.RemainingAddedFuel.Item.Id,
                    state.RemainingAddedFuel.Item.Count,
                    [.. state.RemainingAddedFuel.Item.Instances.Select(item => item.InstanceId)]
                );
            }
            else
            {
                fuel = null;
            }

            var burning = new Types.Workshop.SmeltingSlot.BurningR(
                !state.Completed ? TimeFormatter.FormatTime(state.BurnStartTime) : null,
                !state.Completed ? TimeFormatter.FormatTime(state.BurnEndTime) : null,
                TimeFormatter.FormatDuration(state.RemainingHeat * 1000 / state.CurrentBurningFuel.HeatPerSecond),
                (float)state.CurrentBurningFuel.BurnDuration.TotalMilliseconds * state.CurrentBurningFuel.HeatPerSecond - state.RemainingHeat,
                new Types.Workshop.SmeltingSlot.FuelR(
                    new BurnRate((int)state.CurrentBurningFuel.BurnDuration.TotalMilliseconds, state.CurrentBurningFuel.HeatPerSecond),
                    state.CurrentBurningFuel.Item.Id,
                    state.CurrentBurningFuel.Item.Count,
                    [.. state.CurrentBurningFuel.Item.Instances.Select(item => item.InstanceId)]
                )
            );

            return new Types.Workshop.SmeltingSlot(
                fuel,
                burning,
                activeJob.SessionId,
                activeJob.RecipeId,
                new OutputItem(state.Output.Id, state.Output.Count),
                state.Input.Count > 0 ? [new Types.Workshop.InputItem(state.Input.Id, state.Input.Count, state.Input.Instances.Select(item => item.InstanceId).ToArray())] : [],
                state.CompletedRounds,
                state.AvailableRounds,
                state.TotalRounds,
                !state.Completed ? TimeFormatter.FormatTime(state.NextCompletionTime) : null,
                !state.Completed ? TimeFormatter.FormatTime(state.TotalCompletionTime) : null,
                state.Completed ? State.COMPLETED : State.ACTIVE,
                null,
                null,
                streamVersion
            );
        }

        var burningModel = smeltingSlotModel.Burning;
        var idleBurning = burningModel is not null ? new Types.Workshop.SmeltingSlot.BurningR(
            null,
            null,
            TimeFormatter.FormatDuration(burningModel.RemainingHeat * 1000 / burningModel.Fuel.HeatPerSecond),
            (float)burningModel.Fuel.BurnDuration.TotalMilliseconds * burningModel.Fuel.HeatPerSecond * burningModel.Fuel.Item.Count - burningModel.RemainingHeat,
            new Types.Workshop.SmeltingSlot.FuelR(
                new BurnRate((int)burningModel.Fuel.BurnDuration.TotalMilliseconds, burningModel.Fuel.HeatPerSecond),
                burningModel.Fuel.Item.Id,
                burningModel.Fuel.Item.Count,
                [.. burningModel.Fuel.Item.Instances.Select(item => item.InstanceId)]
            )
        ) : null;
        return new Types.Workshop.SmeltingSlot(null, idleBurning, null, null, null, null, 0, 0, 0, null, null, State.EMPTY, null, null, streamVersion);
    }
}
