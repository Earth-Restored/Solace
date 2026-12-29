using Microsoft.EntityFrameworkCore;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;

namespace Solace.ApiServer.Utils;

internal static class HotbarUtils
{
    public static async Task LimitToInventoryAsync(EarthDbContext earthDb, Guid accountId, HotbarEF hotbar, CancellationToken cancellationToken = default)
    {
        var hotbarItemIds = hotbar.Items
            .Where(item => item is not null)
            .Select(item => item!.Uuid)
            .Distinct()
            .ToList();

        if (hotbarItemIds is [])
        {
            return;
        }

        var inventoryStackableCounts = await earthDb.StackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId && hotbarItemIds.Contains(item.ItemId))
            .ToDictionaryAsync(item => item.ItemId, item => item.Count, cancellationToken);

        var inventoryInstances = await earthDb.NonStackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId && hotbarItemIds.Contains(item.ItemId))
            .GroupBy(item => item.ItemId)
            .ToDictionaryAsync(group => group.Key, group => group.Select(item => item.InstanceId).ToHashSet(), cancellationToken);

        ApplyInventoryLimits(hotbar, inventoryStackableCounts, inventoryInstances);
    }

    internal static void ApplyInventoryLimits(HotbarEF hotbar, Dictionary<Guid, int> inventoryStackableCounts, Dictionary<Guid, HashSet<Guid>> inventoryInstances)
    {
        Dictionary<Guid, int> usedStackableItemCounts = [];
        Dictionary<Guid, HashSet<Guid>> usedNonStackableItemInstances = [];

        for (var index = 0; index < hotbar.Items.Length; index++)
        {
            var item = hotbar.Items[index];
            if (item is null)
            {
                continue;
            }

            if (item.InstanceId is not null)
            {
                if (inventoryInstances.TryGetValue(item.Uuid, out var instances) && instances.Contains(item.InstanceId.Value))
                {
                    var usedItemInstances = usedNonStackableItemInstances.ComputeIfAbsent(item.Uuid, uuid => [])!;

                    if (!usedItemInstances.Add(item.InstanceId.Value))
                    {
                        item = null;
                    }
                }
                else
                {
                    item = null;
                }
            }
            else
            {
                if (item.Count <= 0)
                {
                    item = null;
                }
                else
                {
                    var inventoryCount = inventoryStackableCounts.GetValueOrDefault(item.Uuid, 0);

                    var usedCount = usedStackableItemCounts.GetValueOrDefault(item.Uuid);
                    var availableCount = inventoryCount - usedCount;

                    if (availableCount > 0)
                    {
                        if (availableCount < item.Count)
                        {
                            item = new HotbarEF.Item(item.Uuid, availableCount, null);
                        }

                        usedCount += item.Count;
                        usedStackableItemCounts[item.Uuid] = usedCount;
                    }
                    else
                    {
                        item = null;
                    }
                }
            }

            hotbar.Items[index] = item;
        }
    }
}
