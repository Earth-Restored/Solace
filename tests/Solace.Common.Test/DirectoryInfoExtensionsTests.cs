using BitcoderCZ.IO;
using Solace.Common.Utils;

namespace Solace.Common.Test;

public sealed class DirectoryInfoExtensionsTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "solace-dir-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task CopyTo_RecursiveAndNonRecursive_CopiesExpectedFiles()
    {
        var root = CreateTempDir();
        try
        {
            var src = Path.Combine(root, "src");
            var sub = Path.Combine(src, "nested");
            Directory.CreateDirectory(sub);
            File.WriteAllText(Path.Combine(src, "top.txt"), "top");
            File.WriteAllText(Path.Combine(sub, "deep.txt"), "deep");

            var destRecursive = Path.Combine(root, "dest-rec");
            new DirectoryInfo(src).CopyTo(destRecursive, recursive: true);
            await Assert.That(File.ReadAllText(Path.Combine(destRecursive, "top.txt"))).IsEqualTo("top");
            await Assert.That(File.ReadAllText(Path.Combine(destRecursive, "nested", "deep.txt"))).IsEqualTo("deep");

            var destShallow = Path.Combine(root, "dest-shallow");
            new DirectoryInfo(src).CopyTo(destShallow, recursive: false);
            await Assert.That(File.Exists(Path.Combine(destShallow, "top.txt"))).IsTrue();
            await Assert.That(Directory.Exists(Path.Combine(destShallow, "nested"))).IsFalse();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task CopyTo_MissingSource_ThrowsDirectoryNotFoundException()
    {
        var missing = new DirectoryInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        Action action = () => missing.CopyTo(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        await Assert.That(action).Throws<DirectoryNotFoundException>();
    }

    [Test]
    public async Task CopyFilesTo_DirectoryInfo_SupportsWildcardsLiteralsDeduplicationAndOverwrite()
    {
        var root = CreateTempDir();
        try
        {
            var src = Path.Combine(root, "src");
            var dest = Path.Combine(root, "dest");
            Directory.CreateDirectory(src);
            File.WriteAllText(Path.Combine(src, "a.jar"), "jar-a");
            File.WriteAllText(Path.Combine(src, "b.jar"), "jar-b");
            File.WriteAllText(Path.Combine(src, "c.txt"), "txt-c");

            // Overlapping patterns (*.jar and a.jar) should deduplicate without throwing when overwrite=false
            new DirectoryInfo(src).CopyFilesTo(dest, ["*.jar", "a.jar", " ", "missing.txt", "c.txt"], overwrite: false);

            await Assert.That(File.ReadAllText(Path.Combine(dest, "a.jar"))).IsEqualTo("jar-a");
            await Assert.That(File.ReadAllText(Path.Combine(dest, "b.jar"))).IsEqualTo("jar-b");
            await Assert.That(File.ReadAllText(Path.Combine(dest, "c.txt"))).IsEqualTo("txt-c");

            // Overwrite=true updates existing file
            File.WriteAllText(Path.Combine(src, "a.jar"), "jar-a-v2");
            new DirectoryInfo(src).CopyFilesTo(dest, ["a.jar"], overwrite: true);
            await Assert.That(File.ReadAllText(Path.Combine(dest, "a.jar"))).IsEqualTo("jar-a-v2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task CopyFilesTo_AbsoluteDirectory_SupportsWildcardsAndLiterals()
    {
        var root = CreateTempDir();
        try
        {
            var src = new AbsoluteDirectory(Path.Combine(root, "src"));
            var dest = new AbsoluteDirectory(Path.Combine(root, "dest"));
            src.Create();
            File.WriteAllText(Path.Combine(src.Value, "one.json"), "1");
            File.WriteAllText(Path.Combine(src.Value, "two.json"), "2");

            src.CopyFilesTo(dest, ["*.json", "one.json", ""], overwrite: false);

            await Assert.That(File.ReadAllText(Path.Combine(dest.Value, "one.json"))).IsEqualTo("1");
            await Assert.That(File.ReadAllText(Path.Combine(dest.Value, "two.json"))).IsEqualTo("2");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
