using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Solace.AuthServer.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Playfab;
using Solace.Db.Playfab.Models.Items;
using Solace.Db.Playfab.Models.Tabs;
using Solace.StaticData;

namespace Solace.Common.Asp.Tests;

public sealed class DataSeedUtilsTests
{
    private static PlayfabDbContext CreatePlayfabDb(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<PlayfabDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new PlayfabDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    private static EarthDbContext CreateEarthDb(SqliteConnection connection)
    {
        var options = new DbContextOptionsBuilder<EarthDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new EarthDbContext(options, TimeProvider.System);
        context.Database.EnsureCreated();
        return context;
    }

    private static string CreateTempStaticDataDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"solace-seed-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WritePlayfabStaticData(
        string rootDir,
        string version,
        (Guid Id, string Title, int Cost)[] items,
        (string TabId, string TabTitle)[] tabs)
    {
        var playfabDir = Path.Combine(rootDir, "playfab");
        var itemsDir = Path.Combine(playfabDir, "items");
        var tabsDir = Path.Combine(playfabDir, "store_tabs");

        if (Directory.Exists(playfabDir))
        {
            Directory.Delete(playfabDir, recursive: true);
        }

        Directory.CreateDirectory(itemsDir);
        Directory.CreateDirectory(tabsDir);

        File.WriteAllText(Path.Combine(playfabDir, "version.txt"), version);
        File.WriteAllText(Path.Combine(playfabDir, "store_not_search_query_tags.txt"), string.Empty);

        foreach (var (id, title, cost) in items)
        {
            var json = $$"""
                {
                  "Purchasable": true,
                  "Data": {
                    "Type": "InventoryItem",
                    "Id": "{{id}}",
                    "Cost": {{cost}},
                    "Amount": 1,
                    "Rarity": "Common",
                    "Version": "1.0.0"
                  },
                  "Title": "{{title}}",
                  "Description": "Desc {{title}}",
                  "ThumbnailImageId": null,
                  "CreationDate": "2021-01-01T00:00:00Z",
                  "LastModifiedDate": "2021-01-01T00:00:00Z",
                  "StartDate": "2021-01-01T00:00:00Z",
                  "Id": "{{id}}",
                  "FriendlyId": null,
                  "SourceEntityId": "src",
                  "CreatorEntityId": "creator",
                  "Tags": ["tag1"],
                  "Keywords": {},
                  "Content": null,
                  "TitleTranslations": { "en-US": "{{title}}" },
                  "DescriptionTranslations": { "en-US": "Desc {{title}}" },
                  "ItemReferences": []
                }
                """;
            File.WriteAllText(Path.Combine(itemsDir, $"{id}.json"), json);
        }

        for (var i = 0; i < tabs.Length; i++)
        {
            var (tabId, tabTitle) = tabs[i];
            var json = $$"""
                {
                  "TabId": "{{tabId}}",
                  "TabTitle": "{{tabTitle}}",
                  "TabIcon": "icon_{{tabId}}",
                  "ScreenLayoutQueries": []
                }
                """;
            File.WriteAllText(Path.Combine(tabsDir, $"{i + 1}_{tabId}.json"), json);
        }
    }

    private static void WriteMinimalCatalogStaticData(string rootDir)
    {
        var catalogDir = Path.Combine(rootDir, "catalog");
        Directory.CreateDirectory(catalogDir);
        File.WriteAllText(Path.Combine(catalogDir, "items.json"), "[]");
        File.WriteAllText(Path.Combine(catalogDir, "itemEfficiencyCategories.json"), "[]");
        File.WriteAllText(Path.Combine(catalogDir, "itemJournalGroups.json"), "[]");
        File.WriteAllText(Path.Combine(catalogDir, "recipes.json"), """{"crafting":[],"smelting":[]}""");
        File.WriteAllText(Path.Combine(catalogDir, "nfc.json"), """{"miniFigs":[]}""");
    }

    private static void WriteChallengesStaticData(
        string rootDir,
        string version,
        (Guid SeasonId, int SeasonNumber, int ExclusiveRubies, Guid ChallengeId, int Threshold, string Title, byte[] TextureBytes)[] seasons,
        (Guid ChallengeId, int Threshold, string Title)[] dailyChallenges)
    {
        var challengesDir = Path.Combine(rootDir, "challenges");
        if (Directory.Exists(challengesDir))
        {
            Directory.Delete(challengesDir, recursive: true);
        }

        Directory.CreateDirectory(challengesDir);
        File.WriteAllText(Path.Combine(challengesDir, "version.txt"), version);

        var seasonsDir = Path.Combine(challengesDir, "seasons");
        Directory.CreateDirectory(seasonsDir);
        foreach (var season in seasons)
        {
            var seasonDir = Path.Combine(seasonsDir, $"season_{season.SeasonNumber}");
            var texturesDir = Path.Combine(seasonDir, "textures");
            Directory.CreateDirectory(texturesDir);
            File.WriteAllBytes(Path.Combine(texturesDir, "banner.png"), season.TextureBytes);

            var json = $$"""
                {
                  "id": "{{season.SeasonId}}",
                  "seasonNumber": {{season.SeasonNumber}},
                  "key": "season_{{season.SeasonNumber}}",
                  "translations": {
                    "en_US": {
                      "name": "Season {{season.SeasonNumber}}",
                      "desc": "Season {{season.SeasonNumber}} desc"
                    }
                  },
                  "exclusiveRewards": {
                    "rubies": {{season.ExclusiveRubies}}
                  },
                  "challenges": [
                    {
                      "id": "{{season.ChallengeId}}",
                      "order": 1,
                      "totalThreshold": {{season.Threshold}},
                      "objectiveType": "TappableCollected",
                      "rewards": { "rubies": 10 },
                      "translations": {
                        "en_US": {
                          "descSingle": "{{season.Title}} 1",
                          "descMultiple": "{{season.Title}} %d"
                        }
                      }
                    }
                  ]
                }
                """;
            File.WriteAllText(Path.Combine(seasonDir, "info.json"), json);
        }

        var dailyDir = Path.Combine(challengesDir, "daily");
        Directory.CreateDirectory(dailyDir);
        foreach (var daily in dailyChallenges)
        {
            var json = $$"""
                {
                  "id": "{{daily.ChallengeId}}",
                  "category": "collection",
                  "weight": 1,
                  "totalThreshold": {{daily.Threshold}},
                  "objectiveType": "TappableCollected",
                  "rewards": { "rubies": 5 },
                  "translations": {
                    "en_US": {
                      "title": "{{daily.Title}}",
                      "descSingle": "{{daily.Title}} 1",
                      "descMultiple": "{{daily.Title}} %d"
                    }
                  }
                }
                """;
            File.WriteAllText(Path.Combine(dailyDir, $"{daily.ChallengeId}.json"), json);
        }
    }

    [Test]
    public async Task SeedPlayfabData_SmartAutoUpdate_PreservesUserChangesAndRemovesUntouchedObsolete()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var untouchedItemId = Guid.NewGuid();
            var modifiedItemId = Guid.NewGuid();
            var deletedItemId = Guid.NewGuid();
            var removedUntouchedItemId = Guid.NewGuid();
            var removedModifiedItemId = Guid.NewGuid();
            var newItemId = Guid.NewGuid();
            var customItemId = Guid.NewGuid();

            // v1 initial seed
            WritePlayfabStaticData(
                tempDir,
                "1.0.0",
                [
                    (untouchedItemId, "Untouched V1", 10),
                    (modifiedItemId, "Modified V1", 20),
                    (deletedItemId, "Deleted V1", 30),
                    (removedUntouchedItemId, "Removed Untouched V1", 40),
                    (removedModifiedItemId, "Removed Modified V1", 50),
                ],
                [
                    ("tab_untouched", "Tab Untouched V1"),
                    ("tab_modified", "Tab Modified V1"),
                    ("tab_removed_untouched", "Tab Removed Untouched V1"),
                ]);

            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
                await Assert.That(result.Inserted).IsEqualTo(8);
            }

            // Simulate user customizations
            using (var db = CreatePlayfabDb(connection))
            {
                var modifiedItem = await db.Items.Include(i => i.Data).FirstAsync(i => i.Id == modifiedItemId);
                modifiedItem.Title = "User Custom Title";
                ((InventoryItemDataEF)modifiedItem.Data!).Cost = 999;

                var deletedItem = await db.Items.FirstAsync(i => i.Id == deletedItemId);
                db.Items.Remove(deletedItem);

                var removedModifiedItem = await db.Items.FirstAsync(i => i.Id == removedModifiedItemId);
                removedModifiedItem.Title = "User Kept Removed Item";

                db.Items.Add(new ItemEF { Id = customItemId, Title = "User Brand New Item", Purchasable = true });

                var modifiedTab = await db.Tabs.FirstAsync(t => t.TabId == "tab_modified");
                modifiedTab.TabTitle = "User Custom Tab";

                db.Tabs.Add(new TabEF { TabIndex = 4, TabId = "tab_custom", TabTitle = "Custom Tab", TabIcon = "custom" });

                await db.SaveChangesAsync();
            }

            // v2 auto-update
            WritePlayfabStaticData(
                tempDir,
                "2.0.0",
                [
                    (untouchedItemId, "Untouched V2", 15),
                    (modifiedItemId, "Modified V2", 25),
                    (deletedItemId, "Deleted V2", 35),
                    (newItemId, "New V2", 60),
                ],
                [
                    ("tab_untouched", "Tab Untouched V2"),
                    ("tab_modified", "Tab Modified V2"),
                    ("tab_new", "Tab New V2"),
                ]);

            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);

                await Assert.That(result.Changed).IsTrue();
                await Assert.That(result.Inserted).IsEqualTo(2); // newItemId + tab_new
                await Assert.That(result.Updated).IsEqualTo(2);  // untouchedItemId + tab_untouched
                await Assert.That(result.Removed).IsEqualTo(2);  // removedUntouchedItemId + tab_removed_untouched
                await Assert.That(result.SkippedModified).IsEqualTo(3); // modifiedItemId + removedModifiedItemId + tab_modified
                await Assert.That(result.SkippedDeleted).IsEqualTo(1);  // deletedItemId
            }

            // Verify final DB state
            using (var db = CreatePlayfabDb(connection))
            {
                var untouched = await db.Items.Include(i => i.Data).FirstAsync(i => i.Id == untouchedItemId);
                await Assert.That(untouched.Title).IsEqualTo("Untouched V2");
                await Assert.That(((InventoryItemDataEF)untouched.Data!).Cost).IsEqualTo(15);

                var modified = await db.Items.Include(i => i.Data).FirstAsync(i => i.Id == modifiedItemId);
                await Assert.That(modified.Title).IsEqualTo("User Custom Title");
                await Assert.That(((InventoryItemDataEF)modified.Data!).Cost).IsEqualTo(999);

                await Assert.That(await db.Items.AnyAsync(i => i.Id == deletedItemId)).IsFalse();
                await Assert.That(await db.Items.AnyAsync(i => i.Id == removedUntouchedItemId)).IsFalse();

                var removedModified = await db.Items.FirstOrDefaultAsync(i => i.Id == removedModifiedItemId);
                await Assert.That(removedModified).IsNotNull();
                await Assert.That(removedModified!.Title).IsEqualTo("User Kept Removed Item");

                await Assert.That(await db.Items.AnyAsync(i => i.Id == newItemId)).IsTrue();
                await Assert.That(await db.Items.AnyAsync(i => i.Id == customItemId)).IsTrue();

                var tabUntouched = await db.Tabs.FirstAsync(t => t.TabId == "tab_untouched");
                await Assert.That(tabUntouched.TabTitle).IsEqualTo("Tab Untouched V2");

                var tabModified = await db.Tabs.FirstAsync(t => t.TabId == "tab_modified");
                await Assert.That(tabModified.TabTitle).IsEqualTo("User Custom Tab");

                await Assert.That(await db.Tabs.AnyAsync(t => t.TabId == "tab_removed_untouched")).IsFalse();
                await Assert.That(await db.Tabs.AnyAsync(t => t.TabId == "tab_new")).IsTrue();
                await Assert.That(await db.Tabs.AnyAsync(t => t.TabId == "tab_custom")).IsTrue();
            }

            // Force reset wipes user changes and restores v2 defaults
            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: false, force: true, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();

                var modified = await db.Items.FirstAsync(i => i.Id == modifiedItemId);
                await Assert.That(modified.Title).IsEqualTo("Modified V2");
                await Assert.That(await db.Items.AnyAsync(i => i.Id == deletedItemId)).IsTrue();
                await Assert.That(await db.Items.AnyAsync(i => i.Id == customItemId)).IsFalse();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task SeedPlayfabData_BootstrapExistingDb_BackfillsSameVersionAndUpdatesOlderVersion()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var itemId = Guid.NewGuid();
            WritePlayfabStaticData(tempDir, "1.0.0", [(itemId, "Item V1", 10)], [("tab1", "Tab 1")]);

            // Seed v1 then clear SeededEntities to simulate pre-migration existing DB
            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);
                await db.SeededEntities.ExecuteDeleteAsync();

                var item = await db.Items.FirstAsync(i => i.Id == itemId);
                item.Title = "User Edited On V1";
                await db.SaveChangesAsync();
            }

            // Boot at same version 1.0.0 -> should backfill without modifying data, marking itemId as user-modified
            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsFalse();
                await Assert.That(await db.SeededEntities.CountAsync()).IsEqualTo(2);
            }

            // Now bump to 2.0.0 -> user-edited item should be preserved, untouched tab should update!
            WritePlayfabStaticData(tempDir, "2.0.0", [(itemId, "Item V2", 20)], [("tab1", "Tab 1 V2")]);
            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
                await Assert.That(result.Updated).IsEqualTo(1);
                await Assert.That(result.SkippedModified).IsEqualTo(1);

                var item = await db.Items.FirstAsync(i => i.Id == itemId);
                await Assert.That(item.Title).IsEqualTo("User Edited On V1");
                var tab = await db.Tabs.FirstAsync(t => t.TabId == "tab1");
                await Assert.That(tab.TabTitle).IsEqualTo("Tab 1 V2");
            }

            // Also verify bootstrap when DB is ALREADY behind (empty SeededEntities + older version -> updates existing)
            using (var db = CreatePlayfabDb(connection))
            {
                await db.SeededEntities.ExecuteDeleteAsync();
            }

            WritePlayfabStaticData(tempDir, "3.0.0", [(itemId, "Item V3", 30)], [("tab1", "Tab 1 V3")]);
            using (var db = CreatePlayfabDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedPlayfabDataAsync(db, provider.Playfab, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();

                var item = await db.Items.FirstAsync(i => i.Id == itemId);
                await Assert.That(item.Title).IsEqualTo("Item V3");
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task SeedChallengesData_SmartAutoUpdate_PreservesOperationalSeasonFieldsAndUserEdits()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            WriteMinimalCatalogStaticData(tempDir);

            using var connection = new SqliteConnection("DataSource=:memory:");
            connection.Open();

            var season1Id = Guid.NewGuid();
            var season1ChallengeId = Guid.NewGuid();
            var season2Id = Guid.NewGuid();
            var season2ChallengeId = Guid.NewGuid();

            var dailyUntouchedId = Guid.NewGuid();
            var dailyModifiedId = Guid.NewGuid();
            var dailyDeletedId = Guid.NewGuid();
            var dailyRemovedUntouchedId = Guid.NewGuid();
            var dailyNewId = Guid.NewGuid();

            // v1 initial seed
            WriteChallengesStaticData(
                tempDir,
                "1.0.0",
                [
                    (season1Id, 1, 100, season1ChallengeId, 5, "Season1 V1", [1, 2, 3]),
                    (season2Id, 2, 200, season2ChallengeId, 10, "Season2 V1", [4, 5, 6]),
                ],
                [
                    (dailyUntouchedId, 3, "Daily Untouched V1"),
                    (dailyModifiedId, 4, "Daily Modified V1"),
                    (dailyDeletedId, 5, "Daily Deleted V1"),
                    (dailyRemovedUntouchedId, 6, "Daily Removed V1"),
                ]);

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedChallengesDataAsync(db, provider.Challenges, provider.Catalog, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
            }

            // Simulate admin activating Season 1 (operational fields) + editing/deleting daily challenges
            var activeStart = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using (var db = CreateEarthDb(connection))
            {
                var season1 = await db.Seasons.FirstAsync(s => s.Id == season1Id);
                season1.IsActive = true;
                season1.StartDate = activeStart;

                var dailyModified = await db.Challenges.FirstAsync(c => c.Id == dailyModifiedId);
                dailyModified.TotalThreshold = 99;

                var dailyDeleted = await db.Challenges.FirstAsync(c => c.Id == dailyDeletedId);
                db.Challenges.Remove(dailyDeleted);

                await db.SaveChangesAsync();
            }

            // v2: Season 1 rewards & texture updated; Season 2 removed (inactive & untouched -> should be removed);
            // dailyUntouched updated, dailyModified updated upstream (should skip), dailyDeleted still in staticdata (should not resurrect),
            // dailyRemovedUntouched removed, dailyNew added.
            WriteChallengesStaticData(
                tempDir,
                "2.0.0",
                [
                    (season1Id, 1, 250, season1ChallengeId, 8, "Season1 V2", [7, 8, 9]),
                ],
                [
                    (dailyUntouchedId, 12, "Daily Untouched V2"),
                    (dailyModifiedId, 14, "Daily Modified V2"),
                    (dailyDeletedId, 15, "Daily Deleted V2"),
                    (dailyNewId, 20, "Daily New V2"),
                ]);

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedChallengesDataAsync(db, provider.Challenges, provider.Catalog, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
            }

            using (var db = CreateEarthDb(connection))
            {
                // Season 1 kept its operational IsActive/StartDate AND got its ExclusiveRewards & challenge & asset updated!
                var season1 = await db.Seasons.FirstAsync(s => s.Id == season1Id);
                await Assert.That(season1.IsActive).IsTrue();
                await Assert.That(season1.StartDate).IsEqualTo(activeStart);
                await Assert.That(season1.ExclusiveRewards!.Rubies).IsEqualTo(250);

                var s1Challenge = await db.Challenges.FirstAsync(c => c.Id == season1ChallengeId);
                await Assert.That(s1Challenge.TotalThreshold).IsEqualTo(8);

                var s1Asset = await db.ResourcePackAssets.FirstAsync(a => a.Path == "textures/ui/seasons/season_1/banner.png");
                await Assert.That(s1Asset.Data.SequenceEqual(new byte[] { 7, 8, 9 })).IsTrue();

                // Season 2 was untouched & inactive -> removed along with its challenge & asset
                await Assert.That(await db.Seasons.AnyAsync(s => s.Id == season2Id)).IsFalse();
                await Assert.That(await db.Challenges.AnyAsync(c => c.Id == season2ChallengeId)).IsFalse();
                await Assert.That(await db.ResourcePackAssets.AnyAsync(a => a.Path == "textures/ui/seasons/season_2/banner.png")).IsFalse();

                // Daily challenges
                var dailyUntouched = await db.Challenges.FirstAsync(c => c.Id == dailyUntouchedId);
                await Assert.That(dailyUntouched.TotalThreshold).IsEqualTo(12);

                var dailyModified = await db.Challenges.FirstAsync(c => c.Id == dailyModifiedId);
                await Assert.That(dailyModified.TotalThreshold).IsEqualTo(99);

                await Assert.That(await db.Challenges.AnyAsync(c => c.Id == dailyDeletedId)).IsFalse();
                await Assert.That(await db.Challenges.AnyAsync(c => c.Id == dailyRemovedUntouchedId)).IsFalse();
                await Assert.That(await db.Challenges.AnyAsync(c => c.Id == dailyNewId)).IsTrue();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task ChallengesSeed_PreservesBuildplateSeededEntities()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var dailyId = Guid.CreateVersion7();
            var buildplateId = Guid.CreateVersion7();

            WriteMinimalCatalogStaticData(tempDir);
            WriteChallengesStaticData(tempDir, "1.0.0", [], [(dailyId, 5, "Daily")]);

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            using (var db = CreateEarthDb(connection))
            {
                db.SeededEntities.Add(new Db.Earth.Models.SeededEntity
                {
                    EntityType = StaticBuildplateImporter.TemplateBuildplateEntityType,
                    EntityKey = buildplateId.ToString("D"),
                    ContentHash = "abc123",
                });
                await db.SaveChangesAsync();
            }

            // First-time challenge seed (and force seed) must not delete buildplate SeededEntities
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedChallengesDataAsync(db, provider.Challenges, provider.Catalog, update: true, force: false, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
            }

            using (var db = CreateEarthDb(connection))
            {
                var buildplateSeed = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType
                        && e.EntityKey == buildplateId.ToString("D"));
                await Assert.That(buildplateSeed).IsNotNull();
                await Assert.That(buildplateSeed!.ContentHash).IsEqualTo("abc123");
            }

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                var result = await DataSeedUtils.SeedChallengesDataAsync(db, provider.Challenges, provider.Catalog, update: true, force: true, TimeProvider.System);
                await Assert.That(result.Changed).IsTrue();
            }

            using (var db = CreateEarthDb(connection))
            {
                var buildplateSeed = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType
                        && e.EntityKey == buildplateId.ToString("D"));
                await Assert.That(buildplateSeed).IsNotNull();
                await Assert.That(buildplateSeed!.ContentHash).IsEqualTo("abc123");
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
