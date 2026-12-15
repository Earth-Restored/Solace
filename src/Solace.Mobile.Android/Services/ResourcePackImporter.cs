using System.IO.Compression;

namespace Solace.Mobile.Android.Services;

public static class ResourcePackImporter
{
    public const string GenoaPackFileName = "dba38e59-091a-4826-b76a-a08d7de5a9e2";
    public const string GenoaPackRelativePath = "resourcepacks/genoa/" + GenoaPackFileName;

    public static string GetGenoaPackPath(string filesDir)
        => Path.Combine(filesDir, "staticdata", "resourcepacks", "genoa", GenoaPackFileName);

    public static string GetGenoaMarkerPath(string filesDir)
        => Path.Combine(filesDir, "staticdata", "resourcepacks", "genoa", ".genoa-imported");

    public static string GetMinecraftAssetsDir(string filesDir)
        => Path.Combine(filesDir, "staticdata", "resourcepacks", "java", "1. minecraft", "assets");

    public static bool IsGenoaPackImported(string filesDir)
    {
        var packPath = GetGenoaPackPath(filesDir);
        if (!File.Exists(packPath))
        {
            return false;
        }

        if (File.Exists(GetGenoaMarkerPath(filesDir)))
        {
            return true;
        }

        return new FileInfo(packPath).Length > 100 * 1024;
    }

    public static bool AreMinecraftAssetsImported(string filesDir)
    {
        var assetsDir = GetMinecraftAssetsDir(filesDir);
        return Directory.Exists(assetsDir)
            && Directory.EnumerateFiles(assetsDir, "*", SearchOption.AllDirectories).Any();
    }

    public static async Task ImportGenoaPackAsync(
        string sourcePath,
        string filesDir,
        CancellationToken cancellationToken)
    {
        await using (var archive = await ZipFile.OpenReadAsync(sourcePath, cancellationToken))
        {
            if (archive.Entries.Count == 0)
            {
                throw new InvalidOperationException("Selected file is an empty archive.");
            }
        }

        var targetPath = GetGenoaPackPath(filesDir);
        var genoaDir = Path.GetDirectoryName(targetPath)!;
        Directory.CreateDirectory(genoaDir);

        File.Copy(sourcePath, targetPath, overwrite: true);
        await File.WriteAllTextAsync(GetGenoaMarkerPath(filesDir), DateTimeOffset.UtcNow.ToString("O"), cancellationToken);

        var cacheDir = Path.Combine(filesDir, "staticdata", "resourcepacks", "genoa_cache");
        if (Directory.Exists(cacheDir))
        {
            try
            {
                Directory.Delete(cacheDir, recursive: true);
                Directory.CreateDirectory(cacheDir);
            }
            catch
            {
            }
        }
    }

    public static async Task<int> ImportMinecraftJarAsync(
        string jarPath,
        string filesDir,
        CancellationToken cancellationToken)
    {
        var assetsDest = GetMinecraftAssetsDir(filesDir);
        Directory.CreateDirectory(assetsDest);

        var assetsRoot = Path.GetFullPath(assetsDest);
        if (!assetsRoot.EndsWith(Path.DirectorySeparatorChar))
        {
            assetsRoot += Path.DirectorySeparatorChar;
        }

        await using var archive = await ZipFile.OpenReadAsync(jarPath, cancellationToken);
        var assetEntries = archive.Entries
            .Where(static entry => entry.FullName.StartsWith("assets/", StringComparison.Ordinal)
                && !entry.FullName.EndsWith('/')
                && !entry.FullName.EndsWith('\\'))
            .ToList();

        if (assetEntries.Count == 0)
        {
            throw new InvalidOperationException("Selected .jar does not contain a Minecraft 'assets/' directory. Make sure you selected the Minecraft 1.20.5 client jar.");
        }

        foreach (var entry in assetEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var destinationFile = Path.GetFullPath(Path.Combine(assetsRoot, entry.FullName["assets/".Length..]));
            if (!destinationFile.StartsWith(assetsRoot, StringComparison.Ordinal))
            {
                throw new IOException($"Archive entry '{entry.FullName}' resolves outside assets directory.");
            }

            var destinationDirectory = Path.GetDirectoryName(destinationFile);
            if (!string.IsNullOrEmpty(destinationDirectory))
            {
                Directory.CreateDirectory(destinationDirectory);
            }

            await entry.ExtractToFileAsync(destinationFile, overwrite: true, cancellationToken);
        }

        return assetEntries.Count;
    }
}
