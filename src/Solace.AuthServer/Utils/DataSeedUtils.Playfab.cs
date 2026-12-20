using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Playfab;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab.Models.Tabs;
using Solace.StaticData;

namespace Solace.AuthServer.Utils;

internal static partial class DataSeedUtils
{
    public static async Task<SeedResult> SeedPlayfabDataAsync(PlayfabDbContext playfabDb, Playfab staticData, bool update, bool force, TimeProvider timeProvider, CancellationToken cancellationToken = default)
    {
        var staticDataVersion = staticData.Version;

        await using var transaction = await playfabDb.Database.BeginTransactionAsync(cancellationToken);

        try
        {
            var seedHistory = await playfabDb.SeedingHistory
                .AsTracking()
                .FirstOrDefaultAsync(history => history.Key == PlayfabDataSeedKey, cancellationToken);

            var isFirstTime = seedHistory is null;
            var hasNewVersion = seedHistory is not null && staticDataVersion > seedHistory.Version;
            var hasSeededEntities = !isFirstTime && await playfabDb.SeededEntities.AnyAsync(cancellationToken);
            var needsBackfill = !isFirstTime && !force && !hasSeededEntities && !hasNewVersion;

            var shouldSeed = force || isFirstTime || (update && hasNewVersion) || needsBackfill;
            if (!shouldSeed)
            {
                return default;
            }

            if (isFirstTime || force)
            {
                await playfabDb.Tabs.ExecuteDeleteAsync(cancellationToken);
                await playfabDb.Items.ExecuteDeleteAsync(cancellationToken);
                await playfabDb.ItemData.ExecuteDeleteAsync(cancellationToken);
                await playfabDb.SeededEntities.ExecuteDeleteAsync(cancellationToken);

                var (inserted, _, _, _, _) = await SyncPlayfabDataAsync(
                    playfabDb,
                    staticData,
                    bootstrapUpdateExisting: true,
                    backfillOnly: false,
                    cancellationToken);

                UpsertPlayfabSeedHistory(playfabDb, seedHistory, staticDataVersion, timeProvider.GetUtcNow());
                await playfabDb.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return new SeedResult(Changed: true, Inserted: inserted, Updated: 0, Removed: 0, SkippedModified: 0, SkippedDeleted: 0);
            }

            if (needsBackfill)
            {
                await SyncPlayfabDataAsync(
                    playfabDb,
                    staticData,
                    bootstrapUpdateExisting: false,
                    backfillOnly: true,
                    cancellationToken);

                await playfabDb.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return default;
            }

            var bootstrapUpdateExisting = !hasSeededEntities;
            var result = await SyncPlayfabDataAsync(
                playfabDb,
                staticData,
                bootstrapUpdateExisting: bootstrapUpdateExisting,
                backfillOnly: false,
                cancellationToken);

            UpsertPlayfabSeedHistory(playfabDb, seedHistory, staticDataVersion, timeProvider.GetUtcNow());
            await playfabDb.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            var changed = result.Inserted > 0 || result.Updated > 0 || result.Removed > 0;
            return new SeedResult(changed, result.Inserted, result.Updated, result.Removed, result.SkippedModified, result.SkippedDeleted);
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private static void UpsertPlayfabSeedHistory(PlayfabDbContext playfabDb, Db.Playfab.Models.SeedingHistory? seedHistory, Version version, DateTimeOffset now)
    {
        if (seedHistory is null)
        {
            playfabDb.SeedingHistory.Add(new Db.Playfab.Models.SeedingHistory
            {
                Key = PlayfabDataSeedKey,
                SeededAt = now,
                Version = version,
            });
        }
        else
        {
            seedHistory.SeededAt = now;
            seedHistory.Version = version;
        }
    }

    private static async Task<(int Inserted, int Updated, int Removed, int SkippedModified, int SkippedDeleted)> SyncPlayfabDataAsync(PlayfabDbContext playfabDb, Playfab staticData, bool bootstrapUpdateExisting, bool backfillOnly, CancellationToken cancellationToken)
    {
        var inserted = 0;
        var updated = 0;
        var removed = 0;
        var skippedModified = 0;
        var skippedDeleted = 0;

        var seededRows = await playfabDb.SeededEntities.AsTracking().ToListAsync(cancellationToken);
        var seededMap = seededRows.ToDictionary(row => (row.EntityType, row.EntityKey));

        var existingItems = (await playfabDb.Items
            .AsTracking()
            .Include(item => item.Data)
            .ToListAsync(cancellationToken))
            .ToDictionary(item => item.Id);

        var existingTabs = await playfabDb.Tabs
            .AsTracking()
            .ToListAsync(cancellationToken);
        var existingTabsById = existingTabs.ToDictionary(tab => tab.TabId, StringComparer.Ordinal);
        var usedTabIndices = existingTabs.Select(tab => tab.TabIndex).ToHashSet();

        var seenKeys = new HashSet<(string EntityType, string EntityKey)>();

        // sync items
        foreach (var (itemId, item) in staticData.Items)
        {
            if (item.Data is Playfab.Item.QueryManifestData)
            {
                continue;
            }

            var entityKey = itemId.ToString("D");
            seenKeys.Add((PlayfabItemEntityType, entityKey));

            var desiredItem = BuildPlayfabItem(itemId, item);
            var desiredHash = ComputePlayfabItemHash(desiredItem);

            existingItems.TryGetValue(itemId, out var existingItem);
            seededMap.TryGetValue((PlayfabItemEntityType, entityKey), out var tracked);

            if (backfillOnly)
            {
                var hashToRecord = existingItem is null
                    ? desiredHash
                    : ComputePlayfabItemHash(existingItem) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabItemEntityType, entityKey, hashToRecord);
                continue;
            }

            if (tracked is null)
            {
                if (existingItem is null)
                {
                    playfabDb.Items.Add(desiredItem);
                    existingItems[itemId] = desiredItem;
                    RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabItemEntityType, entityKey, desiredHash);
                    inserted++;
                }
                else if (bootstrapUpdateExisting)
                {
                    var currentHash = ComputePlayfabItemHash(existingItem);
                    if (currentHash != desiredHash)
                    {
                        await ApplyPlayfabItemAsync(playfabDb, existingItem, item, cancellationToken);
                        updated++;
                    }

                    RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabItemEntityType, entityKey, desiredHash);
                }
                else
                {
                    var currentHash = ComputePlayfabItemHash(existingItem);
                    if (currentHash == desiredHash)
                    {
                        RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabItemEntityType, entityKey, desiredHash);
                    }
                    else
                    {
                        RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabItemEntityType, entityKey, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingItem is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputePlayfabItemHash(existingItem);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    await ApplyPlayfabItemAsync(playfabDb, existingItem, item, cancellationToken);
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }
        }

        // sync tabs
        for (var i = 0; i < staticData.StoreTabs.Length; i++)
        {
            var tab = staticData.StoreTabs[i];
            var entityKey = tab.TabId;
            seenKeys.Add((PlayfabTabEntityType, entityKey));

            var desiredTab = BuildPlayfabTab(i + 1, tab);
            var desiredHash = ComputePlayfabTabHash(desiredTab);

            existingTabsById.TryGetValue(tab.TabId, out var existingTab);
            seededMap.TryGetValue((PlayfabTabEntityType, entityKey), out var tracked);

            if (backfillOnly)
            {
                var hashToRecord = existingTab is null
                    ? desiredHash
                    : ComputePlayfabTabHash(existingTab) == desiredHash
                        ? desiredHash
                        : UserModifiedSentinel;

                RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabTabEntityType, entityKey, hashToRecord);
                continue;
            }

            if (tracked is null)
            {
                if (existingTab is null)
                {
                    var tabIndex = AllocateTabIndex(i + 1, usedTabIndices);
                    desiredTab.TabIndex = tabIndex;
                    playfabDb.Tabs.Add(desiredTab);
                    existingTabsById[tab.TabId] = desiredTab;
                    RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabTabEntityType, entityKey, desiredHash);
                    inserted++;
                }
                else if (bootstrapUpdateExisting)
                {
                    var currentHash = ComputePlayfabTabHash(existingTab);
                    if (currentHash != desiredHash)
                    {
                        ApplyPlayfabTab(existingTab, tab);
                        updated++;
                    }

                    RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabTabEntityType, entityKey, desiredHash);
                }
                else
                {
                    var currentHash = ComputePlayfabTabHash(existingTab);
                    if (currentHash == desiredHash)
                    {
                        RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabTabEntityType, entityKey, desiredHash);
                    }
                    else
                    {
                        RecordPlayfabSeededEntity(playfabDb, seededMap, PlayfabTabEntityType, entityKey, UserModifiedSentinel);
                        skippedModified++;
                    }
                }
            }
            else if (existingTab is null)
            {
                skippedDeleted++;
            }
            else
            {
                var currentHash = ComputePlayfabTabHash(existingTab);
                if (currentHash != tracked.ContentHash)
                {
                    skippedModified++;
                }
                else if (desiredHash != tracked.ContentHash)
                {
                    ApplyPlayfabTab(existingTab, tab);
                    tracked.ContentHash = desiredHash;
                    updated++;
                }
            }
        }

        // remove untouched entries that were removed from staticdata
        if (!backfillOnly)
        {
            foreach (var tracked in seededRows)
            {
                if (seenKeys.Contains((tracked.EntityType, tracked.EntityKey)))
                {
                    continue;
                }

                if (tracked.EntityType == PlayfabItemEntityType && Guid.TryParse(tracked.EntityKey, out var itemId))
                {
                    if (!existingItems.TryGetValue(itemId, out var existingItem))
                    {
                        playfabDb.SeededEntities.Remove(tracked);
                    }
                    else if (ComputePlayfabItemHash(existingItem) == tracked.ContentHash)
                    {
                        playfabDb.Items.Remove(existingItem);
                        playfabDb.SeededEntities.Remove(tracked);
                        removed++;
                    }
                    else
                    {
                        playfabDb.SeededEntities.Remove(tracked);
                        skippedModified++;
                    }
                }
                else if (tracked.EntityType == PlayfabTabEntityType)
                {
                    if (!existingTabsById.TryGetValue(tracked.EntityKey, out var existingTab))
                    {
                        playfabDb.SeededEntities.Remove(tracked);
                    }
                    else if (ComputePlayfabTabHash(existingTab) == tracked.ContentHash)
                    {
                        playfabDb.Tabs.Remove(existingTab);
                        playfabDb.SeededEntities.Remove(tracked);
                        removed++;
                    }
                    else
                    {
                        playfabDb.SeededEntities.Remove(tracked);
                        skippedModified++;
                    }
                }
            }
        }

        await playfabDb.SaveChangesAsync(cancellationToken);

        return (inserted, updated, removed, skippedModified, skippedDeleted);
    }

    private static void RecordPlayfabSeededEntity(PlayfabDbContext playfabDb, Dictionary<(string EntityType, string EntityKey), Db.Playfab.Models.SeededEntity> seededMap, string entityType, string entityKey, string contentHash)
    {
        var entry = new Db.Playfab.Models.SeededEntity
        {
            EntityType = entityType,
            EntityKey = entityKey,
            ContentHash = contentHash,
        };
        playfabDb.SeededEntities.Add(entry);
        seededMap[(entityType, entityKey)] = entry;
    }

    private static int AllocateTabIndex(int preferredIndex, HashSet<int> usedTabIndices)
    {
        var chosen = !usedTabIndices.Contains(preferredIndex)
            ? preferredIndex
            : usedTabIndices.Count > 0 ? usedTabIndices.Max() + 1 : 1;

        usedTabIndices.Add(chosen);
        return chosen;
    }

    private static ItemEF BuildPlayfabItem(Guid itemId, Playfab.Item item)
    {
        var itemEF = new ItemEF
        {
            Id = itemId,
            Data = CreatePlayfabItemData(itemId, item.Data),
        };
        itemEF.Data.Item = itemEF;
        PopulatePlayfabItemFields(itemEF, item);
        return itemEF;
    }

    private static async Task ApplyPlayfabItemAsync(PlayfabDbContext playfabDb, ItemEF itemEF, Playfab.Item item, CancellationToken cancellationToken)
    {
        if (itemEF.Data is null || (itemEF.Data is BuildplateDataEF) != (item.Data is Playfab.Item.BuildplateData))
        {
            if (itemEF.Data is not null)
            {
                playfabDb.ItemData.Remove(itemEF.Data);
                await playfabDb.SaveChangesAsync(cancellationToken);
            }

            itemEF.Data = CreatePlayfabItemData(itemEF.Id, item.Data);
            itemEF.Data.Item = itemEF;
        }

        PopulatePlayfabItemFields(itemEF, item);
    }

    private static ItemDataEF CreatePlayfabItemData(Guid itemId, Playfab.Item.ItemData data)
        => data switch
        {
            Playfab.Item.BuildplateData => new BuildplateDataEF
            {
#pragma warning disable CS0618 // Type or member is obsolete
                Id = itemId
#pragma warning restore CS0618 // Type or member is obsolete
            },
            Playfab.Item.InventoryItemData => new InventoryItemDataEF
            {
#pragma warning disable CS0618 // Type or member is obsolete
                Id = itemId
#pragma warning restore CS0618 // Type or member is obsolete
            },
            _ => throw new UnreachableException(),
        };

    private static void PopulatePlayfabItemFields(ItemEF itemEF, Playfab.Item item)
    {
        itemEF.FriendlyId = item.FriendlyId;
        itemEF.Purchasable = item.Purchasable;
        itemEF.Title = item.Title;
        itemEF.Description = item.Description;
        itemEF.ThumbnailImageId = item.ThumbnailImageId;
        itemEF.CreationDate = new DateTimeOffset(item.CreationDate, TimeSpan.Zero);
        itemEF.LastModifiedDate = new DateTimeOffset(item.LastModifiedDate, TimeSpan.Zero);
        itemEF.StartDate = new DateTimeOffset(item.StartDate, TimeSpan.Zero);
        itemEF.SourceEntityId = item.SourceEntityId;
        itemEF.CreatorEntityId = item.CreatorEntityId;
        itemEF.Tags = [.. item.Tags];
        itemEF.Keywords = item.Keywords.ToDictionary(
            entry => entry.Key,
            entry => new KeywordValuesEF
            {
                Values = [.. entry.Value.Values],
            },
            StringComparer.Ordinal);
        itemEF.TitleTranslations = item.TitleTranslations.ToDictionary(StringComparer.Ordinal);
        itemEF.DescriptionTranslations = item.DescriptionTranslations.ToDictionary(StringComparer.Ordinal);
        itemEF.ItemReferences = [.. item.ItemReferences.Select(itemRef =>
            new ItemReferenceEF
            {
                Id = itemRef.Id,
                Amount = itemRef.Amount,
            })];

        switch (item.Data)
        {
            case Playfab.Item.BuildplateData buildplateData:
                {
                    var data = (BuildplateDataEF)itemEF.Data!;
                    data.BuildplateId = buildplateData.Id;
                    data.Cost = buildplateData.Cost;
                    data.Size = buildplateData.Size switch
                    {
                        Playfab.Item.BuildplateSize.Small => BuildplateSizeEF.Small,
                        Playfab.Item.BuildplateSize.Medium => BuildplateSizeEF.Medium,
                        Playfab.Item.BuildplateSize.Large => BuildplateSizeEF.Large,
                        _ => throw new UnreachableException(),
                    };
                    data.UnlockLevel = buildplateData.UnlockLevel;
                    data.Rarity = ConvertPlayfabRarity(buildplateData.Rarity);
                    data.Version = buildplateData.Version;
                    break;
                }
            case Playfab.Item.InventoryItemData inventoryData:
                {
                    var data = (InventoryItemDataEF)itemEF.Data!;
                    data.ItemId = inventoryData.Id;
                    data.Cost = inventoryData.Cost;
                    data.Amount = inventoryData.Amount;
                    data.Rarity = ConvertPlayfabRarity(inventoryData.Rarity);
                    data.Version = inventoryData.Version;
                    break;
                }
            default:
                throw new NotImplementedException();
        }
    }

    private static TabEF BuildPlayfabTab(int tabIndex, Playfab.Tab tab)
    {
        var tabEF = new TabEF
        {
            TabIndex = tabIndex,
            TabId = tab.TabId,
        };
        ApplyPlayfabTab(tabEF, tab);
        return tabEF;
    }

    private static void ApplyPlayfabTab(TabEF tabEF, Playfab.Tab tab)
    {
        tabEF.TabTitle = tab.TabTitle;
        tabEF.TabIcon = tab.TabIcon;
        tabEF.ScreenLayoutQueries = [.. tab.ScreenLayoutQueries.Select(layoutQuery => new ScreenLayoutQueryEF
        {
            ColumnType = layoutQuery.ColumnType switch
            {
                Playfab.Tab.ColumnType.Rectangle => ColumnTypeEF.Rectangle,
                Playfab.Tab.ColumnType.Square => ColumnTypeEF.Square,
                Playfab.Tab.ColumnType.Grid => ColumnTypeEF.Grid,
                _ => throw new UnreachableException(),
            },
            ComponentId = layoutQuery.ComponentId,
            Queries = [.. layoutQuery.Queries.Select(query => new QueryEF
            {
                TopCount = query.TopCount,
                ProductIds = [.. query.ProductIds.Select(Guid.Parse)],
                QueryContentTypes = [.. query.QueryContentTypes.Select(contentType => contentType switch
                {
                    Playfab.ContentType.Durable => ContentTypeEF.Durable,
                    Playfab.ContentType.Collection => ContentTypeEF.Collection,
                    Playfab.ContentType.Bundle => ContentTypeEF.Bundle,
                    Playfab.ContentType.Persona => ContentTypeEF.Persona,
                    Playfab.ContentType.Genoa => ContentTypeEF.Genoa,
                    Playfab.ContentType.BuildplateOffer => ContentTypeEF.BuildplateOffer,
                    Playfab.ContentType.RubyOffer => ContentTypeEF.RubyOffer,
                    Playfab.ContentType.InventoryItemOffer => ContentTypeEF.InventoryItemOffer,
                    _ => throw new UnreachableException(),
                })]
            })],
        })];
    }

    private static RarityEF ConvertPlayfabRarity(Playfab.Item.Rarity rarity)
        => rarity switch
        {
            Playfab.Item.Rarity.None => RarityEF.None,
            Playfab.Item.Rarity.Common => RarityEF.Common,
            Playfab.Item.Rarity.Uncommon => RarityEF.Uncommon,
            Playfab.Item.Rarity.Rare => RarityEF.Rare,
            Playfab.Item.Rarity.Epic => RarityEF.Epic,
            Playfab.Item.Rarity.Legendary => RarityEF.Legendary,
            _ => throw new UnreachableException(),
        };
}
