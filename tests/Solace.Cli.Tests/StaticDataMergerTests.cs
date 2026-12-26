using Solace.Cli.Models;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class StaticDataMergerTests
{
    [Test]
    public async Task Merge_CopiesNewFiles_PreservesGenoaCache_DeletesStale_AndBlocksTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "solace-merge-tests-" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "catalog"));
        Directory.CreateDirectory(Path.Combine(dst, "catalog"));
        Directory.CreateDirectory(Path.Combine(dst, "resourcepacks", "genoa_cache"));
        Directory.CreateDirectory(Path.Combine(dst, "old_dir"));
        try
        {
            File.WriteAllText(Path.Combine(src, "catalog", "items.json"), "new-items");
            File.WriteAllText(Path.Combine(dst, "resourcepacks", "genoa_cache", "keep.zip"), "keep");
            File.WriteAllText(Path.Combine(dst, "old_dir", "stale.json"), "stale");

            var oldManifest = new ReleaseManifest(
                "1.0.0", "stable", "abc", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["old_dir/stale.json"] = "h1",
                    ["resourcepacks/genoa_cache/keep.zip"] = "h2",
                });
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "def", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    ["catalog/items.json"] = "h3",
                    ["../escape.txt"] = "h4",
                });

            var result = StaticDataMerger.Merge(src, dst, oldManifest, newManifest);

            await Assert.That(result.Copied).IsEqualTo(1);
            await Assert.That(result.Deleted).IsEqualTo(1);
            await Assert.That(File.ReadAllText(Path.Combine(dst, "catalog", "items.json"))).IsEqualTo("new-items");
            await Assert.That(File.Exists(Path.Combine(dst, "old_dir", "stale.json"))).IsFalse();
            await Assert.That(Directory.Exists(Path.Combine(dst, "old_dir"))).IsFalse();
            await Assert.That(File.Exists(Path.Combine(dst, "resourcepacks", "genoa_cache", "keep.zip"))).IsTrue();
            await Assert.That(File.Exists(Path.Combine(root, "escape.txt"))).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
