using System.IO.Compression;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Buildplate.Model;

namespace Solace.Common.Test;

public sealed class WorldDataTests
{
    private static readonly string[] RequiredRegions = ["r.0.0.mca", "r.0.-1.mca", "r.-1.0.mca", "r.-1.-1.mca"];

    private static MemoryStream CreateWorldZip(string? metadataJson = null, string? adventureLogicJson = null, bool omitOneRegion = false)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var dir in (string[])["region", "entities"])
            {
                foreach (var file in RequiredRegions)
                {
                    if (omitOneRegion && dir == "entities" && file == "r.-1.-1.mca")
                    {
                        continue;
                    }

                    var entry = zip.CreateEntry($"{dir}/{file}");
                    using var stream = entry.Open();
                    stream.Write([1, 2, 3, 4]);
                }
            }

            if (metadataJson is not null)
            {
                var meta = zip.CreateEntry(WorldData.MetadataFileName);
                using var stream = meta.Open();
                stream.Write(Encoding.UTF8.GetBytes(metadataJson));
            }

            if (adventureLogicJson is not null)
            {
                var adv = zip.CreateEntry(WorldData.AdventureLogicFileName);
                using var stream = adv.Open();
                stream.Write(Encoding.UTF8.GetBytes(adventureLogicJson));
            }
        }

        ms.Position = 0;
        return ms;
    }

    [Test]
    public async Task LoadFromZipAsync_V2MetadataWithAdventureLogic_ParsesAllFields()
    {
        var v2 = new BuildplateMetadataV2(
            Size: 16,
            Offset: 64,
            Night: true,
            Name: "Crystal Cavern",
            RequiredLevel: 5,
            Adventure: new AdventureMetadata(AdventureRarity.RARE, AdventureEncounterType.SHORT_8X8_HOSTILE));

        using var metaStream = new MemoryStream();
        WorldData.WriteMetadata(metaStream, v2);
        var metaJson = Encoding.UTF8.GetString(metaStream.ToArray());
        const string logicJson = """{"waves":3}""";

        using var zipStream = CreateWorldZip(metaJson, logicJson);
        var world = await WorldData.LoadFromZipAsync(zipStream, NullLogger.Instance);

        await Assert.That(world).IsNotNull();
        await Assert.That(world!.Size).IsEqualTo(16);
        await Assert.That(world.Offset).IsEqualTo(64);
        await Assert.That(world.Night).IsTrue();
        await Assert.That(world.Name).IsEqualTo("Crystal Cavern");
        await Assert.That(world.RequiredLevel).IsEqualTo(5);
        await Assert.That(world.Adventure).IsNotNull();
        await Assert.That(world.Adventure!.Rarity).IsEqualTo(AdventureRarity.RARE);
        await Assert.That(world.Adventure.EncounterType).IsEqualTo(AdventureEncounterType.SHORT_8X8_HOSTILE);
        await Assert.That(world.AdventureLogicJson).IsEqualTo(logicJson);
        await Assert.That(world.ServerData.Length).IsGreaterThan(0);
    }

    [Test]
    public async Task LoadFromZipAsync_MissingMetadata_UsesDefaults()
    {
        using var zipStream = CreateWorldZip(metadataJson: null);
        var world = await WorldData.LoadFromZipAsync(zipStream, NullLogger.Instance);

        await Assert.That(world).IsNotNull();
        await Assert.That(world!.Size).IsEqualTo(16);
        await Assert.That(world.Offset).IsEqualTo(63);
        await Assert.That(world.Night).IsFalse();
    }

    [Test]
    public async Task LoadFromZipAsync_MissingRequiredMcaFile_ReturnsNull()
    {
        using var zipStream = CreateWorldZip(omitOneRegion: true);
        var world = await WorldData.LoadFromZipAsync(zipStream, NullLogger.Instance);

        await Assert.That(world).IsNull();
    }

    [Test]
    public async Task LoadMetadata_V1_InvalidSize_And_UnsupportedVersion()
    {
        var v1 = WorldData.LoadMetadata("""{"version":1,"size":8,"offset":60,"night":true}""", NullLogger.Instance);
        await Assert.That(v1).IsNotNull();
        await Assert.That(v1!.Size).IsEqualTo(8);
        await Assert.That(v1.Offset).IsEqualTo(60);
        await Assert.That(v1.Night).IsTrue();

        var badSize = WorldData.LoadMetadata("""{"version":1,"size":12,"offset":60,"night":false}""", NullLogger.Instance);
        await Assert.That(badSize).IsNull();

        var badVersion = WorldData.LoadMetadata("""{"version":99,"size":16,"offset":60,"night":false}""", NullLogger.Instance);
        await Assert.That(badVersion).IsNull();

        var badJson = WorldData.LoadMetadata("{not-valid", NullLogger.Instance);
        await Assert.That(badJson).IsNull();
    }
}
