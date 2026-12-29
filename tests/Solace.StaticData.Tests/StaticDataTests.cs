namespace Solace.StaticData.Tests;

public sealed class StaticDataTests
{
    private static string FindRepoStaticDataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "staticdata");
            if (Directory.Exists(Path.Combine(candidate, "catalog")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository staticdata directory.");
    }

    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "solace-staticdata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task RealStaticData_AllDomainsLoadSuccessfully()
    {
        var provider = new StaticDataProvider(FindRepoStaticDataDir());

        await Assert.That(provider.Catalog.ItemsCatalog.Items.Count).IsGreaterThan(0);
        await Assert.That(provider.Catalog.RecipesCatalog.Crafting.Count).IsGreaterThan(0);
        await Assert.That(provider.Catalog.RecipesCatalog.Smelting.Count).IsGreaterThan(0);
        await Assert.That(provider.Levels.Levels.Length).IsGreaterThan(0);
        await Assert.That(provider.TappablesConfig.Tappables.Length).IsGreaterThan(0);
        await Assert.That(provider.AdventuresConfig.RarityWeights.Count).IsGreaterThan(0);
        await Assert.That(provider.StaticAdventures.Adventures.Length).IsGreaterThan(0);
        await Assert.That(provider.AdventureLootTables.Tables.Count).IsGreaterThan(0);
        await Assert.That(provider.TileRenderer.TagMap1Json).IsNotEmpty();
        await Assert.That(provider.Buildplates.StoreBuildplates.Count()).IsGreaterThan(0);
        await Assert.That(provider.Buildplates.LevelBuildplates.Count()).IsGreaterThan(0);
        await Assert.That(provider.Playfab.Items.Count).IsGreaterThan(0);
        await Assert.That(provider.Playfab.StoreTabs.Length).IsGreaterThan(0);
        await Assert.That(provider.Playfab.Items.Values.Any(i => i.Title == "Home L1" && i.Data is Playfab.Item.QueryManifestData)).IsTrue();
        await Assert.That(provider.Challenges.Seasons.Count).IsGreaterThan(0);
        await Assert.That(provider.Resourcepacks.GenoaDirectory).IsNotNull();
    }

    [Test]
    public async Task PlayerLevels_NonMonotonicXp_ThrowsStaticDataException()
    {
        var dir = CreateTempDir();
        try
        {
            var levelsDir = Path.Combine(dir, "levels");
            Directory.CreateDirectory(levelsDir);
            File.WriteAllText(Path.Combine(levelsDir, "2.json"), """{"ExperienceRequired":100,"Rubies":5,"Items":[],"Buildplates":[]}""");
            File.WriteAllText(Path.Combine(levelsDir, "3.json"), """{"ExperienceRequired":50,"Rubies":5,"Items":[],"Buildplates":[]}""");

            var provider = new StaticDataProvider(dir);
            Action action = () => _ = provider.Levels;

            await Assert.That(action).Throws<StaticDataException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task PlayerLevels_GapInLevelNumbers_StopsBeforeGap()
    {
        var dir = CreateTempDir();
        try
        {
            var levelsDir = Path.Combine(dir, "levels");
            Directory.CreateDirectory(levelsDir);
            File.WriteAllText(Path.Combine(levelsDir, "2.json"), """{"ExperienceRequired":100,"Rubies":5,"Items":[],"Buildplates":[]}""");
            File.WriteAllText(Path.Combine(levelsDir, "4.json"), """{"ExperienceRequired":300,"Rubies":10,"Items":[],"Buildplates":[]}""");

            var provider = new StaticDataProvider(dir);
            await Assert.That(provider.Levels.Levels.Length).IsEqualTo(1);
            await Assert.That(provider.Levels.Levels[0].ExperienceRequired).IsEqualTo(100);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task TappablesConfig_MissingItemCount_ThrowsStaticDataException()
    {
        var dir = CreateTempDir();
        try
        {
            var tapDir = Path.Combine(dir, "tappables");
            Directory.CreateDirectory(tapDir);
            var itemId = Guid.NewGuid();
            File.WriteAllText(
                Path.Combine(tapDir, "oak.json"),
                $$$"""{"Icon":"oak","DropSets":[{"Items":["{{{itemId}}}"],"Chance":10}],"ItemCounts":{}}""");

            var provider = new StaticDataProvider(dir);
            Action action = () => _ = provider.TappablesConfig;

            await Assert.That(action).Throws<StaticDataException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Playfab_NumericTabSorting_And_SyntheticHomeL1Manifest()
    {
        var dir = CreateTempDir();
        try
        {
            var pfDir = Path.Combine(dir, "playfab");
            var tabsDir = Path.Combine(pfDir, "store_tabs");
            var itemsDir = Path.Combine(pfDir, "items");
            Directory.CreateDirectory(tabsDir);
            Directory.CreateDirectory(itemsDir);

            File.WriteAllText(Path.Combine(pfDir, "version.txt"), "1.2.3");
            File.WriteAllText(Path.Combine(pfDir, "store_not_search_query_tags.txt"), "tagA\n\ntagB\n");
            File.WriteAllText(Path.Combine(tabsDir, "10.json"), """{"TabId":"tab10","TabTitle":"Ten","TabIcon":"i10","ScreenLayoutQueries":[]}""");
            File.WriteAllText(Path.Combine(tabsDir, "2.json"), """{"TabId":"tab2","TabTitle":"Two","TabIcon":"i2","ScreenLayoutQueries":[]}""");

            var provider = new StaticDataProvider(dir);
            var playfab = provider.Playfab;

            await Assert.That(playfab.Version).IsEqualTo(new Version(1, 2, 3));
            await Assert.That(playfab.StoreTabs.Length).IsEqualTo(2);
            await Assert.That(playfab.StoreTabs[0].TabId).IsEqualTo("tab2");
            await Assert.That(playfab.StoreTabs[1].TabId).IsEqualTo("tab10");
            await Assert.That(playfab.StoreNotSearchQueryTags).IsEquivalentTo(["tagA", "tagB"]);

            var manifest = playfab.Items.Values.Single();
            await Assert.That(manifest.Title).IsEqualTo("Home L1");
            await Assert.That(manifest.Data).IsTypeOf<Playfab.Item.QueryManifestData>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Resourcepacks_FindResourcepackPath_CacheFirstThenGenoaFallback()
    {
        var dir = CreateTempDir();
        try
        {
            var rpDir = Path.Combine(dir, "resourcepacks");
            var genoaDir = Path.Combine(rpDir, "genoa");
            var cacheDir = Path.Combine(rpDir, "genoa_cache");
            Directory.CreateDirectory(genoaDir);
            Directory.CreateDirectory(cacheDir);

            var genoaFile = Path.Combine(genoaDir, "MyPack.zip");
            File.WriteAllBytes(genoaFile, [1, 2, 3]);

            var cachedId = Guid.NewGuid();
            var cachedFile = Path.Combine(cacheDir, cachedId.ToString());
            File.WriteAllBytes(cachedFile, [4, 5, 6]);

            var rp = new StaticDataProvider(dir).Resourcepacks;

            await Assert.That(rp.FindResourcepackPath("")).IsNull();
            await Assert.That(rp.FindResourcepackPath("   ")).IsNull();
            await Assert.That(rp.FindResourcepackPath("nonexistent")).IsNull();
            await Assert.That(rp.FindResourcepackPath(cachedId.ToString())).IsEqualTo(cachedFile);
            await Assert.That(rp.FindResourcepackPath("mypack")).IsEqualTo(genoaFile);
            await Assert.That(rp.GetCachedResourcepackPath(cachedId)).IsEqualTo(cachedFile);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Catalog_MalformedJson_ThrowsStaticDataException()
    {
        var dir = CreateTempDir();
        try
        {
            var catDir = Path.Combine(dir, "catalog");
            Directory.CreateDirectory(catDir);
            File.WriteAllText(Path.Combine(catDir, "items.json"), "{invalid-json");

            var provider = new StaticDataProvider(dir);
            Action action = () => _ = provider.Catalog;

            await Assert.That(action).Throws<StaticDataException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task TappablesConfig_GetCategory_And_CustomSpawnConfig()
    {
        await Assert.That(TappablesConfig.GetCategory("genoa:tree_oak_a")).IsEqualTo(TappableCategory.Tree);
        await Assert.That(TappablesConfig.GetCategory("stone_mound_a")).IsEqualTo(TappableCategory.Stone);
        await Assert.That(TappablesConfig.GetCategory("grass_mound_b")).IsEqualTo(TappableCategory.Grass);
        await Assert.That(TappablesConfig.GetCategory("chest_tappable")).IsEqualTo(TappableCategory.Chest);
        await Assert.That(TappablesConfig.GetCategory("cow_tappable")).IsEqualTo(TappableCategory.Animal);
        await Assert.That(TappablesConfig.GetCategory("mystery_item")).IsEqualTo(TappableCategory.Other);

        var dir = CreateTempDir();
        try
        {
            var tapDir = Path.Combine(dir, "tappables");
            Directory.CreateDirectory(tapDir);
            File.WriteAllText(
                Path.Combine(tapDir, TappablesConfig.ConfigFileName),
                """
                {
                  "MinCount": 2,
                  "MaxCount": 1,
                  "MaxActivePerTile": 5,
                  "ChancePerSpawnCycle": 150,
                  "MinSpawnDelayMs": -10,
                  "MaxSpawnDelayMs": 5000,
                  "MinDurationMs": 500,
                  "MaxDurationMs": 60000,
                  "RubyDropChance": 42,
                  "CategoryWeights": { "Trees": 60, "Animals": 40 },
                  "TappableWeights": { "tree_oak_a": 10 }
                }
                """);

            var cfg = new StaticDataProvider(dir).TappablesConfig;
            await Assert.That(cfg.MinCount).IsEqualTo(2);
            await Assert.That(cfg.MaxCount).IsEqualTo(2); // clamped >= MinCount
            await Assert.That(cfg.MaxActivePerTile).IsEqualTo(5);
            await Assert.That(cfg.ChancePerSpawnCycle).IsEqualTo(100); // clamped <= 100
            await Assert.That(cfg.MinSpawnDelayMs).IsEqualTo(0); // clamped >= 0
            await Assert.That(cfg.MinDurationMs).IsEqualTo(1000); // clamped >= 1000
            await Assert.That(cfg.RubyDropChance).IsEqualTo(42);
            await Assert.That(cfg.CategoryWeights[TappableCategory.Tree]).IsEqualTo(60);
            await Assert.That(cfg.CategoryWeights[TappableCategory.Animal]).IsEqualTo(40);
            await Assert.That(cfg.TappableWeights["TREE_OAK_A"]).IsEqualTo(10);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Resourcepacks_FindResourcepackPath_BlocksPathTraversalAndRootedPaths()
    {
        var dir = CreateTempDir();
        try
        {
            var rpDir = Path.Combine(dir, "resourcepacks");
            var cacheDir = Path.Combine(rpDir, "genoa_cache");
            var genoaDir = Path.Combine(rpDir, "genoa");
            Directory.CreateDirectory(cacheDir);
            Directory.CreateDirectory(genoaDir);

            var secretFile = Path.Combine(dir, "secret.txt");
            File.WriteAllText(secretFile, "top-secret");

            var validGuid = Guid.NewGuid();
            var validCachedFile = Path.Combine(cacheDir, validGuid.ToString());
            File.WriteAllText(validCachedFile, "cached-pack");

            var basePack = Path.Combine(genoaDir, "basepack.zip");
            File.WriteAllText(basePack, "base-pack");

            var rp = new StaticDataProvider(dir).Resourcepacks;

            await Assert.That(rp.FindResourcepackPath(validGuid.ToString())).IsEqualTo(validCachedFile);
            await Assert.That(rp.FindResourcepackPath("basepack")).IsEqualTo(basePack);
            await Assert.That(rp.FindResourcepackPath("../../secret.txt")).IsNull();
            await Assert.That(rp.FindResourcepackPath(@"..\..\secret.txt")).IsNull();
            await Assert.That(rp.FindResourcepackPath(secretFile)).IsNull();
            await Assert.That(rp.FindResourcepackPath("..")).IsNull();
            await Assert.That(rp.FindResourcepackPath("sub/file")).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
