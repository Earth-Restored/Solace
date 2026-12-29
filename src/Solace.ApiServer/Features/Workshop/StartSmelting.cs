using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using InputItem = Solace.Db.Earth.Models.Player.Workshop.InputItem;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using SmeltingSlotEF = Solace.Db.Earth.Models.Player.Workshop.SmeltingSlotEF;
using Solace.ApiServer.Utils;
using Solace.Common.Exceptions;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("smelting/{slotIndex}/start")]
[MapGroup<ApiV1Group>]
internal static partial class StartSmelting
{
    internal readonly record struct Command(int SlotIndex, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<object>>, BadRequest>> HandleAsync(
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

        const int MaxMultiplier = 64;

        var startRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.StartRequestSmelting, cancellationToken);
        if (startRequest is null || startRequest.Multiplier is < 1 or > MaxMultiplier || startRequest.Input is null)
        {
            return TypedResults.BadRequest();
        }

        if (startRequest.Input.Quantity < 1)
        {
            return TypedResults.BadRequest();
        }

        var recipe = staticData.Catalog.RecipesCatalog.GetSmeltingRecipe(startRequest.RecipeId);
        var inputCatalogItem = staticData.Catalog.ItemsCatalog.GetItem(startRequest.Input.ItemId);
        var fuelCatalogItem = startRequest.Fuel is not null ? staticData.Catalog.ItemsCatalog.GetItem(startRequest.Fuel.ItemId) : null;
        if (recipe is null || inputCatalogItem is null)
        {
            return TypedResults.BadRequest();
        }

        if (inputCatalogItem.Stackable)
        {
            if (startRequest.Input.ItemInstanceIds is { Length: > 0 })
            {
                return TypedResults.BadRequest();
            }
        }
        else
        {
            if (startRequest.Input.ItemInstanceIds is null || startRequest.Input.ItemInstanceIds.Length != startRequest.Input.Quantity || startRequest.Input.ItemInstanceIds.Distinct().Count() != startRequest.Input.Quantity)
            {
                return TypedResults.BadRequest();
            }
        }

        if (startRequest.Fuel is not null)
        {
            if (startRequest.Fuel.Quantity < 0 || fuelCatalogItem is null || fuelCatalogItem.FuelInfo is null)
            {
                return TypedResults.BadRequest();
            }

            if (startRequest.Fuel.Quantity > 0)
            {
                if (fuelCatalogItem.Stackable)
                {
                    if (startRequest.Fuel.ItemInstanceIds is { Length: > 0 })
                    {
                        return TypedResults.BadRequest();
                    }
                }
                else
                {
                    if (startRequest.Fuel.ItemInstanceIds is null || startRequest.Fuel.ItemInstanceIds.Length != startRequest.Fuel.Quantity || startRequest.Fuel.ItemInstanceIds.Distinct().Count() != startRequest.Fuel.Quantity)
                    {
                        return TypedResults.BadRequest();
                    }
                }
            }
        }

        if (recipe.ReturnItemId is not null)
        {
            throw new UnsupportedOperationException();
        }

        if (startRequest.Fuel is not null && fuelCatalogItem!.FuelInfo!.ReturnItemId is not null)
        {
            throw new UnsupportedOperationException();
        }

        if (startRequest.Input.ItemId != recipe.Input || startRequest.Input.Quantity != startRequest.Multiplier)
        {
            return TypedResults.BadRequest();
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var smeltingSlots = await earthDb.SmeltingSlots
            .AsTracking()
            .FirstAsync(smeltingSlots => smeltingSlots.Id == accountId, cancellationToken: cancellationToken);

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        var smeltingSlot = smeltingSlots.Slots[command.SlotIndex - 1];

        if (smeltingSlot.Locked || smeltingSlot.ActiveJob is not null)
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        var results = new ResultsEF.Builder();

        InputItem input;
        if (startRequest.Input.ItemInstanceIds is null or [])
        {
            if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, accountId, startRequest.Input.ItemId, startRequest.Input.Quantity, cancellationToken))
            {
                return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
            }

            input = new InputItem(startRequest.Input.ItemId, startRequest.Input.Quantity, []);
        }
        else
        {
            var instances = await InventoryUtils.TakeInstanceItemsAsync(earthDb, results, accountId, startRequest.Input.ItemId, startRequest.Input.ItemInstanceIds, cancellationToken);
            if (instances is null)
            {
                return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
            }

            input = new InputItem(startRequest.Input.ItemId, startRequest.Input.Quantity, [.. instances.Select(instance => new NonStackableItemInstance(instance.InstanceId, instance.Wear))]);
        }

        SmeltingSlotEF.Fuel? fuel;
        var requiredFuelHeat = checked((long)recipe.HeatRequired * startRequest.Multiplier) - (smeltingSlot.Burning is not null ? smeltingSlot.Burning.RemainingHeat : 0L);
        if (startRequest.Fuel is not null && startRequest.Fuel.Quantity > 0)
        {
            var heatPerFuelItem = checked((long)fuelCatalogItem!.FuelInfo!.HeatPerSecond * fuelCatalogItem.FuelInfo.BurnTime);
            if (heatPerFuelItem <= 0)
            {
                return TypedResults.BadRequest();
            }

            var requiredFuelCountLong = requiredFuelHeat > 0 ? (requiredFuelHeat + heatPerFuelItem - 1) / heatPerFuelItem : 0L;
            if (requiredFuelCountLong > int.MaxValue || startRequest.Fuel.Quantity < requiredFuelCountLong)
            {
                return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
            }

            var requiredFuelCount = (int)requiredFuelCountLong;

            if (requiredFuelCount > 0)
            {
                InputItem fuelItem;
                if (startRequest.Fuel.ItemInstanceIds is null or [])
                {
                    if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, accountId, startRequest.Fuel.ItemId, requiredFuelCount, cancellationToken))
                    {
                        return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
                    }

                    fuelItem = new InputItem(startRequest.Fuel.ItemId, requiredFuelCount, []);
                }
                else
                {
                    var instances = await InventoryUtils.TakeInstanceItemsAsync(earthDb, results, accountId, startRequest.Fuel.ItemId, startRequest.Fuel.ItemInstanceIds.Take(requiredFuelCount), cancellationToken);
                    if (instances is null)
                    {
                        return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
                    }

                    fuelItem = new InputItem(startRequest.Fuel.ItemId, requiredFuelCount, [.. instances.Select(instance => new NonStackableItemInstance(instance.InstanceId, instance.Wear))]);
                }

                fuel = new SmeltingSlotEF.Fuel(fuelItem, TimeSpan.FromSeconds(fuelCatalogItem.FuelInfo.BurnTime), fuelCatalogItem.FuelInfo.HeatPerSecond);
            }
            else
            {
                fuel = null;
            }
        }
        else
        {
            if (requiredFuelHeat > 0)
            {
                return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
            }

            fuel = null;
        }

        await HotbarUtils.LimitToInventoryAsync(earthDb, accountId, hotbar, cancellationToken);

        smeltingSlot.ActiveJob = new SmeltingSlotEF.ActiveSmeltingJob(startRequest.SessionId, recipe.Id, requestStartedOn, input, fuel, startRequest.Multiplier, 0, false);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        results
            .Smelting()
            .Inventory();

        return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
