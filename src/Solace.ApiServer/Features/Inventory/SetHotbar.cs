using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Inventory;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Inventory;

[Handler]
[MapPut("inventory/survival/hotbar")]
[MapGroup<ApiV1Group>]
internal static partial class SetHotbar
{
    internal readonly record struct Command(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<HotbarItem?[]>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        StaticDataProvider staticData,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var setHotbarRequestItems = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.SetHotbarRequestItemArray, cancellationToken);
        if (setHotbarRequestItems is null or { Length: not 7, })
        {
            return TypedResults.BadRequest();
        }

        var hotbar = await earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        for (var index = 0; index < hotbar.Items.Length; index++)
        {
            var item = setHotbarRequestItems[index];
            hotbar.Items[index] = item is not null ? new HotbarEF.Item(item.Id, item.Count, item.InstanceId) : null;
        }

        await HotbarUtils.LimitToInventoryAsync(earthDb, accountId, hotbar, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);

        var itemsCatalog = staticData.Catalog.ItemsCatalog;
        HotbarItem?[] hotbarItems = [.. hotbar.Items.Select(item => item is not null ? new HotbarItem(
            item.Uuid,
            item.Count,
            item.InstanceId,
            item.InstanceId is not null ? ItemWear.WearToHealth(item.Uuid, earthDb.NonStackableItems.AsNoTracking().First(nonStackableItem => nonStackableItem.ProfileId == accountId && nonStackableItem.ItemId == item.Uuid && nonStackableItem.InstanceId == item.InstanceId.Value).Wear, itemsCatalog) : 0.0f
        ) : null)];

        return TypedResults.Ok(new EarthApiResponse<HotbarItem?[]>(hotbarItems));
    }
}
