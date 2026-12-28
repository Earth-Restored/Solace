using System.IO.Compression;
using BitcoderCZ.IO;
using Solace.Common.Utils;

namespace Solace.Common.Test;

public sealed class IOExtensionsTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "solace-io-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task ZipArchiveEntry_IsDirectory_DetectsDirectoriesAndFiles()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("dir/");
            zip.CreateEntry("dir/file.txt");
        }

        ms.Position = 0;
        using var readZip = new ZipArchive(ms, ZipArchiveMode.Read);
        var dirEntry = readZip.GetEntry("dir/")!;
        var fileEntry = readZip.GetEntry("dir/file.txt")!;

        await Assert.That(dirEntry.IsDirectory).IsTrue();
        await Assert.That(fileEntry.IsDirectory).IsFalse();
    }

    [Test]
    public async Task TryFindCompatibleFile_SelectsNewestCompatibleMajorVersion()
    {
        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "mod-1.0.0.jar"), "");
            File.WriteAllText(Path.Combine(dir, "mod-1.2.0.jar"), "");
            File.WriteAllText(Path.Combine(dir, "mod-1.5.3.jar"), "");
            File.WriteAllText(Path.Combine(dir, "mod-2.0.0.jar"), "");
            File.WriteAllText(Path.Combine(dir, "other-1.9.0.jar"), "");

            var found = File.TryFindCompatibleFile(dir, new Version(1, 2, 0), "mod-{{version}}.jar", out var path);

            await Assert.That(found).IsTrue();
            await Assert.That(path).IsEqualTo(Path.Combine(dir, "mod-1.5.3.jar"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task TryFindCompatibleFile_NormalizesRevisionAndHandlesMissingDir()
    {
        var missingFound = File.TryFindCompatibleFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")), new Version(1, 0), "a-{{version}}.jar", out var missingPath);
        await Assert.That(missingFound).IsFalse();
        await Assert.That(missingPath).IsNull();

        var dir = CreateTempDir();
        try
        {
            File.WriteAllText(Path.Combine(dir, "app-1.2.3.jar"), "");

            var found = File.TryFindCompatibleFile(dir, new Version(1, 2, 3, 0), "app-{{version}}.jar", out var path);
            await Assert.That(found).IsTrue();
            await Assert.That(path).IsEqualTo(Path.Combine(dir, "app-1.2.3.jar"));

            var tooOld = File.TryFindCompatibleFile(dir, new Version(1, 3, 0), "app-{{version}}.jar", out var oldPath);
            await Assert.That(tooOld).IsFalse();
            await Assert.That(oldPath).IsNull();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task OpenWriteNew_OverwritesExistingFile()
    {
        var dir = CreateTempDir();
        try
        {
            var filePath = Path.Combine(dir, "data.txt");
            File.WriteAllText(filePath, "old-content-longer");

            using (var fs = File.OpenWriteNew(filePath))
            using (var writer = new StreamWriter(fs))
            {
                writer.Write("new");
            }

            await Assert.That(File.ReadAllText(filePath)).IsEqualTo("new");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task AbsoluteFile_SafeLength_SafeDelete_And_CanExecute()
    {
        var dir = CreateTempDir();
        try
        {
            var missing = new AbsoluteFile(Path.Combine(dir, "nonexistent", "missing.bin"));
            await Assert.That(missing.SafeLength).IsEqualTo(0);
            await Assert.That(missing.CanExecute()).IsFalse();
            missing.SafeDelete(); // should not throw

            var filePath = Path.Combine(dir, "script.sh");
            File.WriteAllBytes(filePath, [1, 2, 3, 4, 5]);
            var file = new AbsoluteFile(filePath);
            await Assert.That(file.SafeLength).IsEqualTo(5);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                await Assert.That(file.CanExecute()).IsFalse();

                File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                await Assert.That(file.CanExecute()).IsTrue();
            }

            file.SafeDelete();
            await Assert.That(file.Exists).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task DirectoryExtensions_Length_SafeLength_TryCreate_SafeDelete()
    {
        var dir = CreateTempDir();
        try
        {
            var missingDir = new AbsoluteDirectory(Path.Combine(dir, "missing"));
            await Assert.That(missingDir.SafeLength).IsEqualTo(0);
            missingDir.SafeDelete(recursive: true); // should not throw

            await Assert.That(missingDir.TryCreate()).IsTrue();
            await Assert.That(missingDir.Exists).IsTrue();

            var sub = Path.Combine(missingDir.Value, "sub");
            Directory.CreateDirectory(sub);
            File.WriteAllBytes(Path.Combine(missingDir.Value, "a.bin"), new byte[10]);
            File.WriteAllBytes(Path.Combine(sub, "b.bin"), new byte[15]);

            await Assert.That(missingDir.Length).IsEqualTo(25);
            await Assert.That(missingDir.SafeLength).IsEqualTo(25);

            missingDir.SafeDelete(recursive: true);
            await Assert.That(missingDir.Exists).IsFalse();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
