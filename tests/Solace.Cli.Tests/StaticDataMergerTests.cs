using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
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

    [Test]
    public async Task Merge_SmartMergesUserModifiedJsonWithBaseArchive()
    {
        var root = Path.Combine(Path.GetTempPath(), "solace-merge-json-" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "tappables"));
        Directory.CreateDirectory(Path.Combine(dst, "tappables"));
        try
        {
            const string rel = "tappables/tappables-spawn.json";
            const string baseJson = """{"MinCount": 1, "MaxCount": 3}""";
            const string userJson = """{"MinCount": 2, "MaxCount": 3}""";
            const string newJson = """{"MinCount": 1, "MaxCount": 5, "RubyDropChance": 50}""";

            var baseZipPath = Path.Combine(root, "base.zip");
            using (var zip = ZipFile.Open(baseZipPath, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(rel);
                using var s = entry.Open();
                s.Write(Encoding.UTF8.GetBytes(baseJson));
            }

            await File.WriteAllTextAsync(Path.Combine(src, rel), newJson);
            await File.WriteAllTextAsync(Path.Combine(dst, rel), userJson);

            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "def", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal) { [rel] = "h-new" });

            var result = StaticDataMerger.Merge(src, dst, oldManifest: null, newManifest, baseJsonArchivePath: baseZipPath);

            await Assert.That(result.Merged).IsEqualTo(1);
            var mergedNode = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(dst, rel)))!.AsObject();
            await Assert.That(mergedNode["MinCount"]!.GetValue<int>()).IsEqualTo(2); // preserved user edit
            await Assert.That(mergedNode["MaxCount"]!.GetValue<int>()).IsEqualTo(5); // applied upstream edit
            await Assert.That(mergedNode["RubyDropChance"]!.GetValue<int>()).IsEqualTo(50); // added upstream key
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task Merge_PreservesModifiedEmailTemplatesAndUpdatesUnmodifiedOnes()
    {
        var root = Path.Combine(Path.GetTempPath(), "solace-merge-email-" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        var dst = Path.Combine(root, "dst");
        Directory.CreateDirectory(Path.Combine(src, "email"));
        Directory.CreateDirectory(Path.Combine(dst, "email"));
        try
        {
            const string unmodifiedRel = "email/confirm-email.html";
            const string modifiedRel = "email/reset-password.html";
            const string removedModifiedRel = "email/legacy-template.txt";

            const string oldConfirmContent = "<p>Old confirm</p>";
            const string newConfirmContent = "<p>New confirm</p>";
            const string oldResetContent = "<p>Old reset</p>";
            const string userResetContent = "<p>Custom server reset</p>";
            const string newResetContent = "<p>New upstream reset</p>";
            const string oldLegacyContent = "Old legacy";
            const string userLegacyContent = "Custom legacy";

            await File.WriteAllTextAsync(Path.Combine(src, unmodifiedRel), newConfirmContent);
            await File.WriteAllTextAsync(Path.Combine(src, modifiedRel), newResetContent);

            await File.WriteAllTextAsync(Path.Combine(dst, unmodifiedRel), oldConfirmContent);
            await File.WriteAllTextAsync(Path.Combine(dst, modifiedRel), userResetContent);
            await File.WriteAllTextAsync(Path.Combine(dst, removedModifiedRel), userLegacyContent);

            static string Sha256Hex(string content)
            {
                return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
            }

            var oldManifest = new ReleaseManifest(
                "1.0.0", "stable", "abc", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    [unmodifiedRel] = Sha256Hex(oldConfirmContent),
                    [modifiedRel] = Sha256Hex(oldResetContent),
                    [removedModifiedRel] = Sha256Hex(oldLegacyContent),
                });
            var newManifest = new ReleaseManifest(
                "1.0.1", "stable", "def", DateTimeOffset.UtcNow,
                new SortedDictionary<string, string>(StringComparer.Ordinal)
                {
                    [unmodifiedRel] = Sha256Hex(newConfirmContent),
                    [modifiedRel] = Sha256Hex(newResetContent),
                });

            var result = StaticDataMerger.Merge(src, dst, oldManifest, newManifest);

            await Assert.That(result.Copied).IsEqualTo(1);
            await Assert.That(result.Preserved).IsEqualTo(2);
            await Assert.That(result.Deleted).IsEqualTo(0);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(dst, unmodifiedRel))).IsEqualTo(newConfirmContent);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(dst, modifiedRel))).IsEqualTo(userResetContent);
            await Assert.That(await File.ReadAllTextAsync(Path.Combine(dst, removedModifiedRel))).IsEqualTo(userLegacyContent);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
