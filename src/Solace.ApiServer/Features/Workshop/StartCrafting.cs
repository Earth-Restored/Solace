using CraftingSlot = Solace.Db.Earth.Models.Player.Workshop.CraftingSlotEF;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using InputItem = Solace.Db.Earth.Models.Player.Workshop.InputItem;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Utils;
using Solace.Common.Exceptions;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth;
using Solace.StaticData;
using System.Diagnostics;

namespace Solace.ApiServer.Features.Workshop;

[Handler]
[MapPost("crafting/{slotIndex}/start")]
[MapGroup<ApiV1Group>]
internal static partial class StartCrafting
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

        var startRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.StartRequestCrafting, cancellationToken);
        if (startRequest is null || startRequest.Multiplier is < 1 or > MaxMultiplier || startRequest.Ingredients is null or [])
        {
            return TypedResults.BadRequest();
        }

        foreach (var item in startRequest.Ingredients)
        {
            if (item is null || item.Quantity < 1)
            {
                return TypedResults.BadRequest();
            }

            var catalogItem = staticData.Catalog.ItemsCatalog.GetItem(item.ItemId);
            if (catalogItem is null)
            {
                return TypedResults.BadRequest();
            }

            if (catalogItem.Stackable)
            {
                if (item.ItemInstanceIds is { Length: > 0 })
                {
                    return TypedResults.BadRequest();
                }
            }
            else
            {
                if (item.ItemInstanceIds is null || item.ItemInstanceIds.Length != item.Quantity || item.ItemInstanceIds.Distinct().Count() != item.Quantity)
                {
                    return TypedResults.BadRequest();
                }
            }
        }

        var recipe = staticData.Catalog.RecipesCatalog.GetCraftingRecipe(startRequest.RecipeId);
        if (recipe is null)
        {
            return TypedResults.BadRequest();
        }

        if (recipe.ReturnItems.Length > 0)
        {
            throw new UnsupportedOperationException();
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var craftingSlots = await earthDb.CraftingSlots
            .AsTracking()
            .FirstAsync(craftingSlots => craftingSlots.Id == accountId, cancellationToken: cancellationToken);

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        var craftingSlot = craftingSlots.Slots[command.SlotIndex - 1];

        if (craftingSlot.Locked || craftingSlot.ActiveJob is not null)
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        var results = new ResultsEF.Builder();

        var providedItems = new InputItem[startRequest.Ingredients.Length];
        for (var index = 0; index < startRequest.Ingredients.Length; index++)
        {
            var item = startRequest.Ingredients[index];
            if (item.ItemInstanceIds is null || item.ItemInstanceIds.Length == 0)
            {
                if (!await InventoryUtils.TakeStackableItemsAsync(earthDb, results, accountId, item.ItemId, item.Quantity, cancellationToken))
                {
                    return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
                }

                providedItems[index] = new InputItem(item.ItemId, item.Quantity, []);
            }
            else
            {
                var instances = await InventoryUtils.TakeInstanceItemsAsync(earthDb, results, accountId, item.ItemId, item.ItemInstanceIds, cancellationToken);
                if (instances is null)
                {
                    return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
                }

                providedItems[index] = new InputItem(item.ItemId, item.Quantity, [.. instances.Select(instance => new NonStackableItemInstance(instance.InstanceId, instance.Wear))]);
            }
        }

        await HotbarUtils.LimitToInventoryAsync(earthDb, accountId, hotbar, cancellationToken);

        var inputItems = new List<List<InputItem>>(recipe.Ingredients.Length);
        foreach (var ingredient in recipe.Ingredients)
        {
            var ingredientItems = new List<InputItem>(providedItems.Length);
            var requiredCount = checked(ingredient.Count * startRequest.Multiplier);
            for (var index = 0; index < providedItems.Length; index++)
            {
                var providedItem = providedItems[index];
                if (providedItem.Count == 0)
                {
                    continue;
                }

                if (!ingredient.PossibleItemIds.Any(id => id == providedItem.Id))
                {
                    continue;
                }

                if (requiredCount > providedItem.Count)
                {
                    requiredCount -= providedItem.Count;
                    ingredientItems.Add(providedItem);
                    providedItems[index] = new InputItem(providedItem.Id, 0, []);
                }
                else
                {
                    NonStackableItemInstance[] takenInstances;
                    NonStackableItemInstance[] remainingInstances;
                    if (providedItem.Instances.Length > 0)
                    {
                        takenInstances = providedItem.Instances[..requiredCount];
                        remainingInstances = providedItem.Instances[requiredCount..];
                    }
                    else
                    {
                        takenInstances = [];
                        remainingInstances = [];
                    }

                    ingredientItems.Add(new InputItem(providedItem.Id, requiredCount, takenInstances));
                    providedItems[index] = new InputItem(providedItem.Id, providedItem.Count - requiredCount, remainingInstances);
                    requiredCount = 0;
                }

                if (requiredCount == 0)
                {
                    break;
                }
            }

            if (requiredCount > 0)
            {
                return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
            }

            if (ingredientItems.Count == 0)
            {
                throw new UnreachableException();
            }

            inputItems.Add(ingredientItems);
        }

        if (inputItems.Count != recipe.Ingredients.Length)
        {
            throw new UnreachableException();
        }

        if (providedItems.Any(item => item.Count > 0))
        {
            return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse()));
        }

        craftingSlot.ActiveJob = new CraftingSlot.ActiveCraftingJob(startRequest.SessionId, recipe.Id, requestStartedOn, [.. inputItems.Select(inputItems1 => new CraftingSlot.InputRow([.. inputItems1]))], startRequest.Multiplier, 0, false);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        results
            .Crafting()
            .Inventory();

        return TypedResults.Ok(new EarthApiResponse<object>(new(), new EarthUpdatesResponse(await results.BuildAsync(earthDb, accountId, cancellationToken))));
    }
}
