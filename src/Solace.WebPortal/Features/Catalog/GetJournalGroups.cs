using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Solace.StaticData;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Catalog;

namespace Solace.WebPortal.Features.Catalog;

[Handler]
[MapGet("journal-groups")]
[MapGroup<CatalogGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetJournalGroups
{
    public sealed record Query;

    private static ValueTask<List<JournalGroupDto>> HandleAsync(
        Query _,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var itemsCatalog = staticData.Catalog.ItemsCatalog;
        var journalGroupsCatalog = staticData.Catalog.ItemJournalGroupsCatalog;

        var result = new List<JournalGroupDto>(itemsCatalog.JournalGroups.Count);
        foreach (var (groupName, itemIds) in itemsCatalog.JournalGroups)
        {
            if (itemIds.Count is 0)
            {
                continue;
            }

            if (journalGroupsCatalog.TryGetGroup(groupName, out var group))
            {
                result.Add(new JournalGroupDto(
                    Guid.TryParse(group.Id, out var id) ? id : null,
                    group.Name,
                    group.ParentCollection.ToString(),
                    group.Order,
                    itemIds.Count
                ));
            }
            else
            {
                result.Add(new JournalGroupDto(
                    null,
                    groupName,
                    null,
                    int.MaxValue,
                    itemIds.Count
                ));
            }
        }

        result.Sort((a, b) =>
        {
            var colCmp = string.Compare(a.ParentCollection ?? "ZZZ", b.ParentCollection ?? "ZZZ", StringComparison.OrdinalIgnoreCase);
            if (colCmp != 0)
            {
                return colCmp;
            }

            var orderCmp = a.Order.CompareTo(b.Order);
            return orderCmp != 0 ? orderCmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        return ValueTask.FromResult(result);
    }
}
