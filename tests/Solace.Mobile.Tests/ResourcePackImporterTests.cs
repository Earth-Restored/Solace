using System.IO.Compression;
using Solace.Mobile.Android.Services;

namespace Solace.Mobile.Tests;

public sealed class ResourcePackImporterTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"solace-mobile-rp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task ImportGenoaPackAsync_ValidZip_WritesMarkerAndClearsCache()
    {
        var dir = CreateTempDir();
        try
        {
            var zipPath = Path.Combine(dir, "pack.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("manifest.json");
                using var s = entry.Open();
                s.Write([1, 2, 3, 4]);
            }

            var cacheDir = Path.Combine(dir, "staticdata", "resourcepacks", "genoa_cache");
            Directory.CreateDirectory(cacheDir);
            var staleCacheFile = Path.Combine(cacheDir, "stale-pack");
            await File.WriteAllTextAsync(staleCacheFile, "old");

            await Assert.That(ResourcePackImporter.IsGenoaPackImported(dir)).IsFalse();

            await ResourcePackImporter.ImportGenoaPackAsync(zipPath, dir, CancellationToken.None);

            await Assert.That(ResourcePackImporter.IsGenoaPackImported(dir)).IsTrue();
            await Assert.That(File.Exists(ResourcePackImporter.GetGenoaMarkerPath(dir))).IsTrue();
            await Assert.That(File.Exists(staleCacheFile)).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ImportGenoaPackAsync_EmptyZip_ThrowsInvalidOperationException()
    {
        var dir = CreateTempDir();
        try
        {
            var emptyZip = Path.Combine(dir, "empty.zip");
            using (ZipFile.Open(emptyZip, ZipArchiveMode.Create)) { }

            await Assert.That(() => ResourcePackImporter.ImportGenoaPackAsync(emptyZip, dir, CancellationToken.None))
                .Throws<InvalidOperationException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task ImportMinecraftJarAsync_ExtractsAssets_RejectsMissingAssets_AndBlocksZipSlip()
    {
        var dir = CreateTempDir();
        try
        {
            // Valid jar
            var validJar = Path.Combine(dir, "mc.jar");
            using (var zip = ZipFile.Open(validJar, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("assets/minecraft/textures/dirt.png");
                using var s = entry.Open();
                s.Write([10, 20, 30]);
            }

            await Assert.That(ResourcePackImporter.AreMinecraftAssetsImported(dir)).IsFalse();
            var count = await ResourcePackImporter.ImportMinecraftJarAsync(validJar, dir, CancellationToken.None);
            await Assert.That(count).IsEqualTo(1);
            await Assert.That(ResourcePackImporter.AreMinecraftAssetsImported(dir)).IsTrue();

            // Missing assets/
            var noAssetsJar = Path.Combine(dir, "no-assets.jar");
            using (var zip = ZipFile.Open(noAssetsJar, ZipArchiveMode.Create))
            {
                zip.CreateEntry("META-INF/MANIFEST.MF");
            }

            await Assert.That(() => ResourcePackImporter.ImportMinecraftJarAsync(noAssetsJar, dir, CancellationToken.None))
                .Throws<InvalidOperationException>();

            // Zip-slip traversal
            var evilJar = Path.Combine(dir, "evil.jar");
            using (var zip = ZipFile.Open(evilJar, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("assets/../../escape.txt");
                using var s = entry.Open();
                s.Write([1, 2, 3]);
            }

            await Assert.That(() => ResourcePackImporter.ImportMinecraftJarAsync(evilJar, dir, CancellationToken.None))
                .Throws<IOException>();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
