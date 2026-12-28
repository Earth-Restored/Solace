using Microsoft.Extensions.Logging.Abstractions;
using Solace.StaticData;

namespace Solace.TappablesGenerator.Tests;

public sealed class TappablesGeneratorTests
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

    [Test]
    public async Task TileUtils_XYToInt_PacksCoordinates()
    {
        var packed = TileUtils.XYToInt(100, 200);
        await Assert.That(packed >> 16).IsEqualTo(100);
        await Assert.That(packed & 0xFFFF).IsEqualTo(200);
    }

    [Test]
    public async Task TappableGenerator_GeneratesValidTappables_ImmediateAndDelayed()
    {
        var staticData = new StaticDataProvider(FindRepoStaticDataDir());
        var generator = new TappableGenerator(staticData, NullLogger<TappableGenerator>.Instance);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        var immediate = generator.GenerateTappables(35210, 21495, now, immediateSpawn: true).ToList();
        await Assert.That(immediate.Count).IsGreaterThanOrEqualTo(1);
        await Assert.That(immediate.Count).IsLessThanOrEqualTo(3);

        foreach (var t in immediate)
        {
            await Assert.That(t.SpawnTime).IsEqualTo(now);
            await Assert.That(t.ValidFor).IsGreaterThanOrEqualTo(TimeSpan.FromMinutes(2));
            await Assert.That(t.ValidFor).IsLessThanOrEqualTo(TimeSpan.FromMinutes(5));
            await Assert.That(t.Items.Length).IsGreaterThan(0);
            await Assert.That(t.Icon).IsNotEmpty();
        }

        var delayed = generator.GenerateTappables(35210, 21495, now, immediateSpawn: false).ToList();
        foreach (var t in delayed)
        {
            await Assert.That(t.SpawnTime).IsGreaterThanOrEqualTo(now.AddMilliseconds(staticData.TappablesConfig.MinSpawnDelayMs));
            await Assert.That(t.SpawnTime).IsLessThanOrEqualTo(now.AddMilliseconds(staticData.TappablesConfig.MaxSpawnDelayMs));
        }

        if (staticData.TappablesConfig.MaxActivePerTile > 0)
        {
            var capped = generator.GenerateTappables(35210, 21495, now, immediateSpawn: true, existingCount: staticData.TappablesConfig.MaxActivePerTile).ToList();
            await Assert.That(capped.Count).IsEqualTo(0);
        }
    }

    [Test]
    public async Task EncounterGenerator_GeneratesEncounterAndRespectsMaxCount()
    {
        var staticData = new StaticDataProvider(FindRepoStaticDataDir());
        var generator = new EncounterGenerator(staticData, NullLogger<EncounterGenerator>.Instance);
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

        // Roll until at least one encounter spawns (MinCount may be 0 with probabilistic ChancePerSpawnCycle)
        Encounter? spawned = null;
        for (var attempt = 0; attempt < 200 && spawned is null; attempt++)
        {
            spawned = generator.GenerateEncounters(35210, 21495, now, immediateSpawn: true, existingCount: 0).FirstOrDefault();
        }

        await Assert.That(spawned).IsNotNull();
        await Assert.That(spawned!.SpawnTime).IsEqualTo(now);
        await Assert.That(spawned.EncounterBuildplateId).IsNotEmpty();
        await Assert.That(spawned.Icon).IsNotEmpty();

        // existingCount >= MaxCount => no spawn
        var capped = generator.GenerateEncounters(35210, 21495, now, immediateSpawn: true, existingCount: generator.MaxCount).ToList();
        await Assert.That(capped.Count).IsEqualTo(0);
    }

    [Test]
    public async Task Generators_ParallelInvocation_IsThreadSafe()
    {
        var staticData = new StaticDataProvider(FindRepoStaticDataDir());
        var tapGen = new TappableGenerator(staticData, NullLogger<TappableGenerator>.Instance);
        var encGen = new EncounterGenerator(staticData, NullLogger<EncounterGenerator>.Instance);
        var now = DateTimeOffset.UtcNow;

        var totalTappables = 0;
        var totalEncounters = 0;
        Parallel.For(0, 100, i =>
        {
            var tCount = tapGen.GenerateTappables(35000 + i, 21000 + i, now, immediateSpawn: true).Count();
            var eCount = encGen.GenerateEncounters(35000 + i, 21000 + i, now, immediateSpawn: true, existingCount: 0).Count();
            Interlocked.Add(ref totalTappables, tCount);
            Interlocked.Add(ref totalEncounters, eCount);
        });

        await Assert.That(totalTappables).IsGreaterThanOrEqualTo(100);
        await Assert.That(totalEncounters).IsGreaterThan(0);
    }
}
