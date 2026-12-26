using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Inventory;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Inventory;

[Handler]
[MapGet("inventory/survival")]
[MapGroup<ApiV1Group>]
internal static partial class GetInventory
{
    internal readonly record struct Query(HttpContext HttpContext);

    private sealed record JournalEntryDto(Guid ItemId, DateTimeOffset FirstSeen, DateTimeOffset LastSeen);

    private static async ValueTask<Results<Ok<EarthApiResponse<InventoryResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var catalog = staticData.Catalog;

        var stackableItems = await earthDb.StackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId)
            .ToListAsync(cancellationToken);

        var nonStackableItems = await earthDb.NonStackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId)
            .GroupBy(instance => instance.ItemId)
            .ToListAsync(cancellationToken);

        var hotbar = await earthDb.Hotbars
            .AsNoTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        var journalEntries = await earthDb.JournalEntries
            .AsNoTracking()
            .Where(entry => entry.ProfileId == accountId)
            .Select(entry => new JournalEntryDto(entry.ItemId, entry.FirstSeen, entry.LastSeen))
            .ToDictionaryAsync(entry => entry.ItemId, cancellationToken);

        Dictionary<Guid, int> hotbarItemCounts = [];
        foreach (var item in hotbar.Items)
        {
            if (item is not null)
            {
                hotbarItemCounts[item.Uuid] = hotbarItemCounts.GetValueOrDefault(item.Uuid, 0) + item.Count;
            }
        }

        HashSet<Guid> hotbarItemInstances = [];
        foreach (var item in hotbar.Items)
        {
            if (item is not null && item.InstanceId is not null)
            {
                hotbarItemInstances.Add(item.InstanceId.Value);
            }
        }

        var inventoryResponse = new InventoryResponse(
            [.. hotbar.Items.Select(item => item is not null ? new HotbarItem(
                item.Uuid,
                item.Count,
                item.InstanceId,
                item.InstanceId is not null
                    ? ItemWear.WearToHealth(item.Uuid, nonStackableItems.FirstOrDefault(nonStackableGroup => nonStackableGroup.Key == item.Uuid)?.FirstOrDefault(nonStackableItem => nonStackableItem.InstanceId == item.InstanceId.Value)?.Wear ?? 0, catalog.ItemsCatalog)
                    : 0.0f
                ) : null)],
            [.. stackableItems.Select(item =>
            {
                var uuid = item.ItemId;
                var count = item.Count - hotbarItemCounts.GetValueOrDefault(uuid);
                if (!journalEntries.TryGetValue(uuid, out var itemJournalEntry))
                {
                    var now = timeProvider.GetUtcNow();
                    itemJournalEntry = new JournalEntryDto(uuid, now, now);
                }

                var firstSeen = TimeFormatter.FormatTime(itemJournalEntry.FirstSeen);
                var lastSeen = TimeFormatter.FormatTime(itemJournalEntry.LastSeen);

                return new StackableInventoryItem(
                    uuid,
                    count,
                    1,
                    new StackableInventoryItemTime(firstSeen),
                    new StackableInventoryItemTime(lastSeen)
                );
            })],
            [.. nonStackableItems.Select(group =>
            {
                var uuid = group.Key;
                if (!journalEntries.TryGetValue(uuid, out var itemJournalEntry))
                {
                    var now = timeProvider.GetUtcNow();
                    itemJournalEntry = new JournalEntryDto(uuid, now, now);
                }

                var firstSeen = TimeFormatter.FormatTime(itemJournalEntry.FirstSeen);
                var lastSeen = TimeFormatter.FormatTime(itemJournalEntry.LastSeen);
                return new NonStackableInventoryItem(
                    uuid,
                    [.. group.Where(instance => !hotbarItemInstances.Contains(instance.InstanceId)).Select(instance => new NonStackableInventoryItemInstance(instance.InstanceId, ItemWear.WearToHealth(uuid, instance.Wear, catalog.ItemsCatalog)))],
                    1,
                    new NonStackableInventoryItemTime(firstSeen),
                    new NonStackableInventoryItemTime(lastSeen)
                );
            })]
        );

        return TypedResults.Ok(new EarthApiResponse<InventoryResponse>(inventoryResponse));
    }
}
