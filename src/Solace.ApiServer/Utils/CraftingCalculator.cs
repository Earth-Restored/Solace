using System.Diagnostics;
using Solace.Db.Earth.Models.Player.Workshop;
using Solace.StaticData;

namespace Solace.ApiServer.Utils;

internal static class CraftingCalculator
{
    public static State CalculateState(DateTimeOffset currentTime, CraftingSlotEF.ActiveCraftingJob activeJob, Catalog catalog)
    {
        var recipe = catalog.RecipesCatalog.Crafting.Where(craftingRecipe => craftingRecipe.Id == activeJob.RecipeId).First();

        var roundDuration = TimeSpan.FromSeconds(recipe.Duration);
        var completedRounds = activeJob.FinishedEarly ? activeJob.TotalRounds : int.Min((int)((currentTime - activeJob.StartTime) / roundDuration), activeJob.TotalRounds);
        var availableRounds = completedRounds - activeJob.CollectedRounds;

        LinkedList<InputItem> input = [];
        if (activeJob.Input.Length != recipe.Ingredients.Length)
        {
            throw new InvalidOperationException();
        }

        for (var index = 0; index < recipe.Ingredients.Length; index++)
        {
            var usedCount = recipe.Ingredients[index].Count * completedRounds;
            var inputItems = activeJob.Input[index].Items;
            foreach (var inputItem in inputItems)
            {
                if (usedCount == 0)
                {
                    input.AddLast(inputItem);
                }
                else if (usedCount > inputItem.Count)
                {
                    usedCount -= inputItem.Count;
                }
                else
                {
                    if (inputItem.Instances.Length > 0)
                    {
                        if (inputItem.Instances.Length != inputItem.Count)
                        {
                            throw new UnreachableException();
                        }

                        input.AddLast(new InputItem(inputItem.Id, inputItem.Count - usedCount, inputItem.Instances[usedCount..]));
                    }
                    else
                    {
                        input.AddLast(new InputItem(inputItem.Id, inputItem.Count - usedCount, []));
                    }

                    usedCount = 0;
                }
            }
        }

        return new State(
            completedRounds,
            availableRounds,
            activeJob.TotalRounds,
            [.. input],
            new State.OutputItem(recipe.Output.ItemId, recipe.Output.Count),
            activeJob.StartTime + roundDuration * (completedRounds + 1),
            activeJob.StartTime + roundDuration * activeJob.TotalRounds,
            completedRounds == activeJob.TotalRounds
        );
    }

    internal sealed record State(
        int CompletedRounds,
        int AvailableRounds,
        int TotalRounds,
        InputItem[] Input,
        State.OutputItem Output,
        DateTimeOffset NextCompletionTime,
        DateTimeOffset TotalCompletionTime,
        bool Completed
    )
    {
        internal sealed record OutputItem(
            Guid Id,
            int Count
        );
    }

    // TODO: make this configurable
    public static FinishPrice CalculateFinishPrice(TimeSpan remainingTime)
    {
        if (remainingTime < TimeSpan.Zero)
        {
            throw new ArgumentException($"{nameof(remainingTime)} is negative.", nameof(remainingTime));
        }

        if (remainingTime == TimeSpan.Zero)
        {
            return new FinishPrice(0, TimeSpan.Zero);
        }

        var wholeSeconds = (long)remainingTime.TotalSeconds;
        var periods = wholeSeconds / 10;
        if (wholeSeconds % 10 > 0)
        {
            periods += 1;
        }

        var priceLong = periods * 5L;
        var price = priceLong > int.MaxValue ? int.MaxValue : (int)priceLong;
        var changesAt = periods > 0 ? TimeSpan.FromSeconds((periods - 1) * 10.0) : TimeSpan.Zero;
        var validFor = remainingTime - changesAt;

        return new FinishPrice(price, validFor);
    }

    internal sealed record FinishPrice(
        int Price,
        TimeSpan ValidFor
    );

    // TODO: make this configurable
    public static int CalculateUnlockPrice(int slotIndex)
        => slotIndex is < 1 or > 3
        ? throw new ArgumentOutOfRangeException(nameof(slotIndex))
        : slotIndex * 5;
}
