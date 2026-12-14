using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using System.Diagnostics;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Inventory;
using Solace.ApiServer.Utils;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;
using Microsoft.EntityFrameworkCore;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}/inventory/survival")]
internal sealed class InventoryController : SolaceControllerBase
{
    private readonly EarthDbContext _earthDb;
    private readonly Catalog _catalog;
    private readonly ChallengeService _challengeService;
    private readonly TimeProvider _timeProvider;

    public InventoryController(EarthDbContext earthDB, StaticDataProvider staticData, ChallengeService challengeService, TimeProvider timeProvider)
    {
        _earthDb = earthDB;
        _catalog = staticData.Catalog;
        _challengeService = challengeService;
        _timeProvider = timeProvider;
    }

    [HttpGet]
    public async Task<Results<Ok<EarthApiResponse<InventoryResponse>>, BadRequest>> GetInventory(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var stackableItems = await _earthDb.StackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId)
            .ToListAsync(cancellationToken);

        var nonStackableItems = await _earthDb.NonStackableItems
            .AsNoTracking()
            .Where(item => item.ProfileId == accountId)
            .GroupBy(instance => instance.ItemId)
            .ToListAsync(cancellationToken);

        var hotbar = await _earthDb.Hotbars
            .AsNoTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        var journalEntries = await _earthDb.JournalEntries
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

        var inventoryResponse = new Types.Inventory.InventoryResponse(
            [.. hotbar.Items.Select(item => item is not null ? new HotbarItem(
                item.Uuid,
                item.Count,
                item.InstanceId,
                item.InstanceId is not null
                    ? ItemWear.WearToHealth(item.Uuid, nonStackableItems.FirstOrDefault(nsi => nsi.Key == item.Uuid)?.FirstOrDefault(nsi => nsi.InstanceId == item.InstanceId.Value)?.Wear ?? 0, _catalog.ItemsCatalog)
                    : 0.0f
                ) : null)],
            [.. stackableItems.Select(item =>
            {
                var uuid = item.ItemId;
                var count = item.Count - hotbarItemCounts.GetValueOrDefault(uuid);
                if (!journalEntries.TryGetValue(uuid, out var itemJournalEntry))
                {
                    var now = _timeProvider.GetUtcNow();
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
                    var now = _timeProvider.GetUtcNow();
                    itemJournalEntry = new JournalEntryDto(uuid, now, now);
                }

                var firstSeen = TimeFormatter.FormatTime(itemJournalEntry.FirstSeen);
                var lastSeen = TimeFormatter.FormatTime(itemJournalEntry.LastSeen);
                return new NonStackableInventoryItem(
                    uuid,
                    [.. group.Where(instance => !hotbarItemInstances.Contains(instance.InstanceId)).Select(instance => new NonStackableInventoryItemInstance(instance.InstanceId, ItemWear.WearToHealth(uuid, instance.Wear, _catalog.ItemsCatalog)))],
                    1,
                    new NonStackableInventoryItemTime(firstSeen),
                    new NonStackableInventoryItemTime(lastSeen)
                );
            })]
        );

        return TypedResults.Ok(new EarthApiResponse<InventoryResponse>(inventoryResponse));
    }

    [HttpPut("hotbar")]
    public async Task<Results<Ok<EarthApiResponse<HotbarItem?[]>>, BadRequest>> SetHotbar(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var setHotbarRequestItems = await Request.Body.AsJsonAsync(AppJsonContext.Default.SetHotbarRequestItemArray, cancellationToken);
        if (setHotbarRequestItems is null or { Length: not 7, })
        {
            return TypedResults.BadRequest();
        }

        var hotbar = await _earthDb.Hotbars
            .AsTracking()
            .FirstAsync(hotbar => hotbar.Id == accountId, cancellationToken: cancellationToken);

        for (var index = 0; index < hotbar.Items.Length; index++)
        {
            var item = setHotbarRequestItems[index];
            hotbar.Items[index] = item is not null ? new HotbarEF.Item(item.Id, item.Count, item.InstanceId) : null;
        }

        await HotbarUtils.LimitToInventoryAsync(_earthDb, accountId, hotbar, cancellationToken);

        await _earthDb.SaveChangesAsync(cancellationToken);

        HotbarItem?[] hotbarItems = [.. hotbar.Items.Select(item => item is not null ? new HotbarItem(
            item.Uuid,
            item.Count,
            item.InstanceId,
            item.InstanceId is not null ? ItemWear.WearToHealth(item.Uuid, _earthDb.NonStackableItems.AsNoTracking().First(nsi => nsi.ProfileId == accountId && nsi.ItemId == item.Uuid && nsi.InstanceId == item.InstanceId.Value).Wear, _catalog.ItemsCatalog) : 0.0f
        ) : null)];

        return TypedResults.Ok(new EarthApiResponse<HotbarItem?[]>(hotbarItems));
    }

    [HttpPost("{itemId}/consume")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> ConsumeItem(Guid itemId, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        // request.timestamp
        var requestStartedOn = HttpContext.GetTimestamp();

        var item = _catalog.ItemsCatalog.GetItem(itemId);

        if (item is null || item.ConsumeInfo is null)
        {
            return TypedResults.BadRequest();
        }

        var profileHealth = await _earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == accountId)
            .Select(profile => profile.Health)
            .FirstAsync(cancellationToken: cancellationToken);

        var boosts = await _earthDb.Boosts
            .AsNoTracking()
            .FirstAsync(boosts => boosts.Id == accountId, cancellationToken: cancellationToken);

        var results = new ResultsEF.Builder();

        if (!await InventoryUtils.TakeStackableItemsAsync(_earthDb, results, accountId, itemId, 1, cancellationToken))
        {
            return TypedResults.Ok(EarthApiResponse.Default);
        }

        Guid? unlockedReturnItemId = null;
        var returnItemIdNullable = item.ConsumeInfo.ReturnItemId;
        if (returnItemIdNullable is { } returnItemId)
        {
            var returnItem = _catalog.ItemsCatalog.GetItem(returnItemId);
            Debug.Assert(returnItem is not null);

            if (returnItem.Stackable)
            {
                await InventoryUtils.AddStackableItemsAsync(_earthDb, results, accountId, returnItemId, 1, cancellationToken);
            }
            else
            {
                await InventoryUtils.AddInstanceItemsAsync(_earthDb, results, accountId, returnItemId, 1, cancellationToken);
            }

            if (await JournalUtils.AddCollectedItemAsync(_earthDb, results, accountId, returnItemId, requestStartedOn, 1, cancellationToken) == 0)
            {
                if (returnItem.JournalEntry is not null)
                {
                    await TokenUtils.AddTokenAsync(_earthDb, results, new JournalItemUnlockedTokenEF(accountId, returnItemId), cancellationToken);
                    unlockedReturnItemId = returnItemId;
                }
            }
        }

        var healing = item.ConsumeInfo.Heal;

        var healingMultiplier = Common.Utils.BoostUtils.GetActiveStatModifiers(boosts, requestStartedOn, _catalog).FoodMultiplier;
        if (healingMultiplier > 0)
        {
            healing = healing * (healingMultiplier + 100) / 100;
        }

        var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, requestStartedOn, _catalog);
        profileHealth += healing;
        if (profileHealth > maxPlayerHealth)
        {
            profileHealth = maxPlayerHealth;
        }

        await _earthDb.Profiles
            .Where(profile => profile.Id == accountId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(profile => profile.Health, profileHealth), cancellationToken);

        await _earthDb.SaveChangesAsync(cancellationToken);

        if (unlockedReturnItemId is { } unlockedItemId)
        {
            await _challengeService.TrackObjectiveProgressAsync(_earthDb, accountId, ObjectiveTypeEF.JournalItemUnlocked, unlockedItemId, 1, results, cancellationToken);
        }

        results
            .Inventory()
            .Journal()
            .Profile();

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, accountId, cancellationToken))));
    }

    internal sealed record SetHotbarRequestItem(
        Guid Id,
        int Count,
        Guid? InstanceId
    );

    private sealed record JournalEntryDto(Guid ItemId, DateTimeOffset FirstSeen, DateTimeOffset LastSeen);
}
