using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Buildplate.Model;
using Solace.Common.Asp;
using Solace.Db.Earth;
using Solace.Db.Earth.Models;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;

namespace Solace.Common.Asp.Tests;

public sealed class StaticBuildplateImporterTests
{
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
        var dir = Path.Combine(Path.GetTempPath(), $"solace-bp-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteStoreBuildplate(string rootDir, Guid id, string name, byte[] payloadBytes)
    {
        var storeDir = Path.Combine(rootDir, "buildplates", "store");
        Directory.CreateDirectory(storeDir);
        WriteBuildplateZip(Path.Combine(storeDir, $"{id:D}.zip"), name, requiredLevel: null, payloadBytes);
    }

    private static void WriteLevelBuildplate(string rootDir, Guid id, string name, int? requiredLevel, byte[] payloadBytes)
    {
        var levelDir = Path.Combine(rootDir, "buildplates", "level");
        Directory.CreateDirectory(levelDir);
        WriteBuildplateZip(Path.Combine(levelDir, $"{id:D}.zip"), name, requiredLevel, payloadBytes);
    }

    private static void WriteBuildplateZip(string zipPath, string name, int? requiredLevel, byte[] payloadBytes)
    {
        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var metaEntry = zip.CreateEntry("buildplate_metadata.json");
        using (var writer = new StreamWriter(metaEntry.Open()))
        {
            writer.Write(JsonSerializer.Serialize(new
            {
                version = 2,
                size = 16,
                offset = 34,
                night = false,
                name,
                requiredLevel,
            }));
        }

        var dataEntry = zip.CreateEntry("payload.bin");
        using var ds = dataEntry.Open();
        ds.Write(payloadBytes);
    }

    private static Func<Guid, string, Stream, bool, TemplateBuildplateTypeEF, CancellationToken, Task<TemplateBuildplateEF?>> CreateFakeImport(
        EarthDbContext db,
        HashSet<Guid> objectStore,
        List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)> importCalls)
        => async (id, name, stream, overwrite, type, ct) =>
        {
            importCalls.Add((id, name, overwrite, type));

            var serverDataId = Guid.CreateVersion7();
            var previewId = Guid.CreateVersion7();
            objectStore.Add(serverDataId);
            objectStore.Add(previewId);

            var existing = await db.TemplateBuildplates.AsTracking().FirstOrDefaultAsync(t => t.Id == id, ct);
            if (existing is not null)
            {
                if (!overwrite)
                {
                    return null;
                }

                objectStore.Remove(existing.ServerDataObjectId);
                objectStore.Remove(existing.PreviewObjectId);

                existing.Name = name;
                existing.Type = type;
                existing.ServerDataObjectId = serverDataId;
                existing.PreviewObjectId = previewId;
                await db.SaveChangesAsync(ct);
                return existing;
            }

            var template = new TemplateBuildplateEF
            {
                Id = id,
                Name = name,
                Type = type,
                Size = 16,
                Offset = 0,
                BlocksPerMeter = 33,
                Night = false,
                ServerDataObjectId = serverDataId,
                PreviewObjectId = previewId,
            };

            db.TemplateBuildplates.Add(template);
            await db.SaveChangesAsync(ct);
            return template;
        };

    [Test]
    public async Task StoreBuildplate_ImportsStoresHash_SkipsWhenUnchanged_ReimportsWhenModified()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var bpId = Guid.CreateVersion7();
            WriteStoreBuildplate(tempDir, bpId, "Cozy Cottage", [1, 2, 3, 4]);

            var objectStore = new HashSet<Guid>();
            var importCalls = new List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            // 1. Initial import
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((bpId, "Cozy Cottage", false, TemplateBuildplateTypeEF.Store));

            string initialHash;
            Guid initialServerDataId;
            using (var db = CreateEarthDb(connection))
            {
                var template = await db.TemplateBuildplates.FirstAsync(t => t.Id == bpId);
                initialServerDataId = template.ServerDataObjectId;
                await Assert.That(template.Type).IsEqualTo(TemplateBuildplateTypeEF.Store);

                var seeded = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType && e.EntityKey == bpId.ToString("D"));
                await Assert.That(seeded).IsNotNull();
                initialHash = seeded!.ContentHash;
            }

            // 2. Second run with unchanged zip -> skipped
            importCalls.Clear();
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(0);

            // 3. Modify zip bytes -> re-imported in place (overwrite = true), hash updated
            WriteStoreBuildplate(tempDir, bpId, "Cozy Cottage", [1, 2, 3, 4, 5, 6]);
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((bpId, "Cozy Cottage", true, TemplateBuildplateTypeEF.Store));

            using (var db = CreateEarthDb(connection))
            {
                var template = await db.TemplateBuildplates.FirstAsync(t => t.Id == bpId);
                await Assert.That(template.ServerDataObjectId).IsNotEqualTo(initialServerDataId);

                var seeded = await db.SeededEntities.FirstAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType && e.EntityKey == bpId.ToString("D"));
                await Assert.That(seeded.ContentHash).IsNotEqualTo(initialHash);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task ExistingTemplateWithoutHash_ReimportsInPlace_AndPreservesPlayerBuildplateTemplateId()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var bpId = Guid.CreateVersion7();
            var profileId = Guid.CreateVersion7();
            var playerBpId = Guid.CreateVersion7();
            var oldServerDataId = Guid.CreateVersion7();
            var oldPreviewId = Guid.CreateVersion7();

            WriteStoreBuildplate(tempDir, bpId, "Legacy Plate", [10, 20, 30]);

            var objectStore = new HashSet<Guid> { oldServerDataId, oldPreviewId };
            var importCalls = new List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            // Simulate pre-existing server DB (template + player buildplate referencing it, NO SeededEntity row)
            using (var db = CreateEarthDb(connection))
            {
                db.Profiles.Add(new ProfileEF
                {
                    Id = profileId,
                    WebPortalAccountId = null,
                    CreatedDate = DateTimeOffset.UtcNow,
                    Username = "tester",
                    ProfilePictureUrl = string.Empty,
                });
                db.TemplateBuildplates.Add(new TemplateBuildplateEF
                {
                    Id = bpId,
                    Name = "[STORE] Legacy Plate",
                    Size = 16,
                    Offset = 0,
                    BlocksPerMeter = 33,
                    Night = false,
                    ServerDataObjectId = oldServerDataId,
                    PreviewObjectId = oldPreviewId,
                });
                db.PlayerBuildplates.Add(new PlayerBuildplateEF
                {
                    Id = playerBpId,
                    ProfileId = profileId,
                    TemplateId = bpId,
                    Name = "Legacy Plate",
                    Size = 16,
                    Offset = 0,
                    BlocksPerMeter = 33,
                    Night = false,
                    ServerDataObjectId = Guid.CreateVersion7(),
                    PreviewObjectId = Guid.CreateVersion7(),
                    LastModified = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();
            }

            // First startup after upgrade -> should re-import in place and record hash
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0].Overwrite).IsTrue();

            using (var db = CreateEarthDb(connection))
            {
                var playerBp = await db.PlayerBuildplates.FirstAsync(p => p.Id == playerBpId);
                await Assert.That(playerBp.TemplateId).IsEqualTo(bpId);

                var seeded = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType && e.EntityKey == bpId.ToString("D"));
                await Assert.That(seeded).IsNotNull();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task MissingObjectStoreBlob_ReimportsEvenWhenHashMatches()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var bpId = Guid.CreateVersion7();
            WriteStoreBuildplate(tempDir, bpId, "Lost Blob", [42, 43]);

            var objectStore = new HashSet<Guid>();
            var importCalls = new List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);

            // Simulate missing object in object store
            objectStore.Clear();
            importCalls.Clear();

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0].Overwrite).IsTrue();
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task LevelBuildplates_MaintainDeterministicOrder_AndReimportOnInfoOrZipChange()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var bp1 = Guid.CreateVersion7();
            var bp2 = Guid.CreateVersion7();
            WriteLevelBuildplate(tempDir, bp1, "Starter", 1, [1, 2, 3]);
            WriteLevelBuildplate(tempDir, bp2, "Meadow", 5, [4, 5, 6]);

            var objectStore = new HashSet<Guid>();
            var importCalls = new List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            // 1. Initial import
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportLevelBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(2);

            using (var db = CreateEarthDb(connection))
            {
                var t1 = await db.TemplateBuildplates.FirstAsync(t => t.Id == bp1);
                var t2 = await db.TemplateBuildplates.FirstAsync(t => t.Id == bp2);
                await Assert.That(t1.Order).IsEqualTo(1000);
                await Assert.That(t1.RequiredLevel).IsEqualTo(1);
                await Assert.That(t1.Type).IsEqualTo(TemplateBuildplateTypeEF.LevelUp);
                await Assert.That(t2.Order).IsEqualTo(1001);
                await Assert.That(t2.RequiredLevel).IsEqualTo(5);
                await Assert.That(t2.Type).IsEqualTo(TemplateBuildplateTypeEF.LevelUp);
            }

            // 2. Update only bp2's .info (bp1 is skipped, bp2 keeps Order = 1001)
            WriteLevelBuildplate(tempDir, bp2, "Sunny Meadow", 6, [4, 5, 6]);
            importCalls.Clear();

            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportLevelBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((bp2, "Sunny Meadow", true, TemplateBuildplateTypeEF.LevelUp));

            using (var db = CreateEarthDb(connection))
            {
                var t2 = await db.TemplateBuildplates.FirstAsync(t => t.Id == bp2);
                await Assert.That(t2.Order).IsEqualTo(1001);
                await Assert.That(t2.RequiredLevel).IsEqualTo(6);
                await Assert.That(t2.Name).IsEqualTo("Sunny Meadow");
                await Assert.That(t2.Type).IsEqualTo(TemplateBuildplateTypeEF.LevelUp);
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public async Task FailedImport_DoesNotRecordHash_AndRetriesNextRun()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var bpId = Guid.CreateVersion7();
            WriteStoreBuildplate(tempDir, bpId, "Flaky Plate", [9, 9, 9]);

            var objectStore = new HashSet<Guid>();
            var importCalls = new List<(Guid Id, string Name, bool Overwrite, TemplateBuildplateTypeEF Type)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            // 1. Failing import (returns null)
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    (_, _, _, _, _, _) => Task.FromResult<TemplateBuildplateEF?>(null),
                    NullLogger.Instance);
            }

            using (var db = CreateEarthDb(connection))
            {
                var seeded = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType && e.EntityKey == bpId.ToString("D"));
                await Assert.That(seeded).IsNull();
            }

            // 2. Subsequent run retries and succeeds
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportStoreBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            using (var db = CreateEarthDb(connection))
            {
                var seeded = await db.SeededEntities.FirstOrDefaultAsync(
                    e => e.EntityType == StaticBuildplateImporter.TemplateBuildplateEntityType && e.EntityKey == bpId.ToString("D"));
                await Assert.That(seeded).IsNotNull();
            }
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static void WriteAdventureBuildplate(string rootDir, string rarityFolder, Guid id, string name, int size, byte[] payloadBytes)
    {
        var advDir = Path.Combine(rootDir, "adventures", rarityFolder);
        Directory.CreateDirectory(advDir);
        var zipPath = Path.Combine(advDir, $"{id:D}.zip");

        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var metaEntry = zip.CreateEntry("buildplate_metadata.json");
        using (var ms = metaEntry.Open())
        using (var writer = new StreamWriter(ms))
        {
            var rarityUpper = rarityFolder.ToUpperInvariant();
            var metaJson = JsonSerializer.Serialize(new
            {
                version = 2,
                size,
                offset = 60,
                night = false,
                name,
                adventure = new
                {
                    rarity = rarityUpper,
                    encounterType = $"Short{size}X{size}Hostile",
                    weight = 10,
                    blocksPerMeter = 1,
                    chestRarity = rarityUpper,
                },
            });
            writer.Write(metaJson);
        }

        var dataEntry = zip.CreateEntry("payload.bin");
        using var ds = dataEntry.Open();
        ds.Write(payloadBytes);
    }

    private static Func<StaticAdventures.StaticAdventure, Stream, bool, CancellationToken, Task<EncounterBuildplateEF?>> CreateFakeAdventureImport(
        EarthDbContext db,
        HashSet<Guid> objectStore,
        List<(Guid Id, string Name, bool Overwrite)> importCalls)
        => async (adventure, stream, overwrite, ct) =>
        {
            importCalls.Add((adventure.Id, adventure.Name, overwrite));

            var serverDataId = Guid.CreateVersion7();
            var previewId = Guid.CreateVersion7();
            objectStore.Add(serverDataId);
            objectStore.Add(previewId);

            var existing = await db.EncounterBuildplates.AsTracking().FirstOrDefaultAsync(e => e.Id == adventure.Id, ct);
            if (existing is not null)
            {
                if (!overwrite)
                {
                    return null;
                }

                objectStore.Remove(existing.ServerDataObjectId);
                if (existing.PreviewObjectId is { } oldPreview)
                {
                    objectStore.Remove(oldPreview);
                }

                existing.Name = adventure.Name;
                existing.Rarity = adventure.Rarity;
                existing.EncounterType = adventure.EncounterType;
                existing.ServerDataObjectId = serverDataId;
                existing.PreviewObjectId = previewId;
                await db.SaveChangesAsync(ct);
                return existing;
            }

            var created = new EncounterBuildplateEF
            {
                Id = adventure.Id,
                Name = adventure.Name,
                Rarity = adventure.Rarity,
                EncounterType = adventure.EncounterType,
                MapIcon = adventure.MapIcon,
                Size = 4,
                Offset = 60,
                BlocksPerMeter = adventure.BlocksPerMeter,
                Night = adventure.Night,
                Weight = adventure.Weight,
                ChestRarity = adventure.ChestRarity,
                ServerDataObjectId = serverDataId,
                PreviewObjectId = previewId,
            };
            db.EncounterBuildplates.Add(created);
            await db.SaveChangesAsync(ct);
            return created;
        };

    [Test]
    public async Task AdventureBuildplates_SkipsWhenUnchanged_ReseedsOnZipChangeAndMissingObjects()
    {
        var tempDir = CreateTempStaticDataDir();
        try
        {
            var advId = Guid.CreateVersion7();
            WriteAdventureBuildplate(tempDir, "common", advId, "Test Cave", 4, [1, 2, 3]);

            var objectStore = new HashSet<Guid>();
            var importCalls = new List<(Guid Id, string Name, bool Overwrite)>();

            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            // 1. Initial import
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportAdventureBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeAdventureImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((advId, "Test Cave", false));

            // 2. Unchanged re-run skips
            importCalls.Clear();
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportAdventureBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeAdventureImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(0);

            // 3. Updated zip triggers re-seed with overwrite=true
            WriteAdventureBuildplate(tempDir, "common", advId, "Test Cave v2", 8, [4, 5, 6]);
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportAdventureBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeAdventureImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((advId, "Test Cave v2", true));

            // 4. Missing object store data triggers re-seed even with same hash
            objectStore.Clear();
            importCalls.Clear();
            using (var db = CreateEarthDb(connection))
            {
                var provider = new StaticDataProvider(tempDir);
                await StaticBuildplateImporter.ImportAdventureBuildplatesAsync(
                    db,
                    provider,
                    (oid, _) => Task.FromResult(objectStore.Contains(oid)),
                    CreateFakeAdventureImport(db, objectStore, importCalls),
                    NullLogger.Instance);
            }

            await Assert.That(importCalls.Count).IsEqualTo(1);
            await Assert.That(importCalls[0]).IsEqualTo((advId, "Test Cave v2", true));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
