using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Solace.Cli.Models;

namespace Solace.Cli.Services;

internal static class StaticDataMerger
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string GetBaseJsonArchivePath(string workingDirectory)
    {
        var dataDir = Path.Combine(workingDirectory, "data");
        return Directory.Exists(dataDir)
            ? Path.Combine(dataDir, ".solace-staticdata-base.zip")
            : Path.Combine(workingDirectory, ".solace-staticdata-base.zip");
    }

    public static StaticDataMergeResult Merge(string sourceStaticDataDir, string targetStaticDataDir, ReleaseManifest? oldManifest, ReleaseManifest newManifest, string? baseJsonArchivePath = null, Action<int>? onTotalKnown = null, Action? onItemProcessed = null)
    {
        Directory.CreateDirectory(targetStaticDataDir);

        var copied = 0;
        var deleted = 0;
        var preserved = 0;
        var merged = 0;

        var genoaDir = Path.Combine(targetStaticDataDir, "resourcepacks", "genoa");
        var genoaAlreadyPopulated = Directory.Exists(genoaDir) &&
            Directory.EnumerateFileSystemEntries(genoaDir).Any();

        var newFiles = newManifest.StaticDataFiles.Count > 0
            ? newManifest.StaticDataFiles.Keys.ToHashSet(StringComparer.Ordinal)
            : Directory.EnumerateFiles(sourceStaticDataDir, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(sourceStaticDataDir, file).Replace('\\', '/'))
                .ToHashSet(StringComparer.Ordinal);

        var oldFileCount = oldManifest?.StaticDataFiles.Count ?? 0;
        onTotalKnown?.Invoke(newFiles.Count + oldFileCount);

        ZipArchive? baseArchive = null;
        if (!string.IsNullOrEmpty(baseJsonArchivePath) && File.Exists(baseJsonArchivePath))
        {
            try
            {
                baseArchive = ZipFile.OpenRead(baseJsonArchivePath);
            }
            catch
            {
                baseArchive = null;
            }
        }

        try
        {
            foreach (var relativePath in newFiles)
            {
                try
                {
                    var normalized = relativePath.Replace('\\', '/').TrimStart('/');
                    if (IsUnsafeRelativePath(normalized))
                    {
                        continue;
                    }

                    if (IsNeverOverwritePath(normalized, genoaAlreadyPopulated))
                    {
                        preserved++;
                        continue;
                    }

                    var source = Path.Combine(sourceStaticDataDir, normalized);
                    if (!File.Exists(source))
                    {
                        continue;
                    }

                    var destination = Path.Combine(targetStaticDataDir, normalized);
                    var destinationDirectory = Path.GetDirectoryName(destination);
                    if (!string.IsNullOrEmpty(destinationDirectory))
                    {
                        Directory.CreateDirectory(destinationDirectory);
                    }

                    if (ShouldSmartMergeJson(normalized) && File.Exists(destination))
                    {
                        var outcome = MergeJsonFile(normalized, source, destination, oldManifest, baseArchive);
                        if (outcome is JsonMergeOutcome.Merged)
                        {
                            merged++;
                            continue;
                        }

                        if (outcome is JsonMergeOutcome.Preserved)
                        {
                            preserved++;
                            continue;
                        }
                    }

                    if (ShouldPreserveIfModified(normalized) && File.Exists(destination) && !IsUnmodifiedFromManifest(normalized, destination, oldManifest))
                    {
                        preserved++;
                        continue;
                    }

                    File.Copy(source, destination, overwrite: true);
                    copied++;
                }
                finally
                {
                    onItemProcessed?.Invoke();
                }
            }
        }
        finally
        {
            baseArchive?.Dispose();
        }

        if (oldManifest is not null && oldManifest.StaticDataFiles.Count > 0)
        {
            foreach (var oldRelativePath in oldManifest.StaticDataFiles.Keys)
            {
                try
                {
                    var normalized = oldRelativePath.Replace('\\', '/').TrimStart('/');
                    if (IsUnsafeRelativePath(normalized) || newFiles.Contains(normalized) || IsNeverDeletePath(normalized))
                    {
                        continue;
                    }

                    var targetFile = Path.Combine(targetStaticDataDir, normalized);
                    if (File.Exists(targetFile))
                    {
                        if (ShouldPreserveModifiedOnDelete(normalized) && !IsUnmodifiedFromManifest(normalized, targetFile, oldManifest))
                        {
                            preserved++;
                            continue;
                        }

                        File.Delete(targetFile);
                        deleted++;
                        PruneEmptyParentDirectories(Path.GetDirectoryName(targetFile), targetStaticDataDir);
                    }
                }
                finally
                {
                    onItemProcessed?.Invoke();
                }
            }
        }
        else
        {
            deleted += CleanupStaleVersionedMods(targetStaticDataDir, newFiles);
        }

        if (!string.IsNullOrEmpty(baseJsonArchivePath))
        {
            SaveBaseJsonArchive(sourceStaticDataDir, baseJsonArchivePath);
        }

        return new StaticDataMergeResult(copied, deleted, preserved, merged);
    }

    public static void SaveBaseJsonArchive(string staticDataDir, string archivePath)
    {
        if (!Directory.Exists(staticDataDir))
        {
            return;
        }

        try
        {
            var archiveDir = Path.GetDirectoryName(archivePath);
            if (!string.IsNullOrEmpty(archiveDir))
            {
                Directory.CreateDirectory(archiveDir);
            }

            var tempPath = $"{archivePath}.tmp";
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }

            using (var archive = ZipFile.Open(tempPath, ZipArchiveMode.Create))
            {
                foreach (var file in Directory.EnumerateFiles(staticDataDir, "*.json", SearchOption.AllDirectories))
                {
                    var normalized = Path.GetRelativePath(staticDataDir, file).Replace('\\', '/');
                    if (!ShouldSmartMergeJson(normalized))
                    {
                        continue;
                    }

                    archive.CreateEntryFromFile(file, normalized, CompressionLevel.SmallestSize);
                }
            }

            File.Move(tempPath, archivePath, overwrite: true);
        }
        catch
        {
        }
    }

    private enum JsonMergeOutcome
    {
        Overwrite,
        Merged,
        Preserved,
    }

    private static JsonMergeOutcome MergeJsonFile(string normalizedPath, string sourcePath, string destinationPath, ReleaseManifest? oldManifest, ZipArchive? baseArchive)
    {
        var destHash = ComputeSha256Hex(destinationPath);

        // unmodified relative to installed manifest
        if (oldManifest is not null
            && oldManifest.StaticDataFiles.TryGetValue(normalizedPath, out var oldHash)
            && string.Equals(destHash, oldHash, StringComparison.OrdinalIgnoreCase))
        {
            return JsonMergeOutcome.Overwrite;
        }

        var sourceHash = ComputeSha256Hex(sourcePath);
        if (string.Equals(destHash, sourceHash, StringComparison.OrdinalIgnoreCase))
        {
            return JsonMergeOutcome.Preserved;
        }

        var baseJson = ReadEntryFromArchive(baseArchive, normalizedPath);
        var userJson = File.ReadAllText(destinationPath, Encoding.UTF8);
        var newJson = File.ReadAllText(sourcePath, Encoding.UTF8);

        if (!JsonConfigMerger.TryMerge(baseJson, userJson, newJson, out var mergedJson))
        {
            return JsonMergeOutcome.Preserved;
        }

        File.WriteAllText(destinationPath, mergedJson + Environment.NewLine, Utf8NoBom);
        return JsonMergeOutcome.Merged;
    }

    private static string? ReadEntryFromArchive(ZipArchive? archive, string normalizedPath)
    {
        if (archive is null)
        {
            return null;
        }

        var entry = archive.GetEntry(normalizedPath);
        if (entry is null)
        {
            return null;
        }

        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexStringLower(hash);
    }

    private static bool ShouldSmartMergeJson(string normalizedPath)
        => normalizedPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
           !normalizedPath.StartsWith("resourcepacks/", StringComparison.OrdinalIgnoreCase);

    private static bool ShouldPreserveIfModified(string normalizedPath)
        => normalizedPath.StartsWith("email/", StringComparison.OrdinalIgnoreCase) &&
           (normalizedPath.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ||
            normalizedPath.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));

    private static bool ShouldPreserveModifiedOnDelete(string normalizedPath)
        => ShouldPreserveIfModified(normalizedPath) ||
           (normalizedPath.StartsWith("email/", StringComparison.OrdinalIgnoreCase) && ShouldSmartMergeJson(normalizedPath));

    private static bool IsUnmodifiedFromManifest(string normalizedPath, string filePath, ReleaseManifest? oldManifest)
    {
        if (oldManifest is null || !oldManifest.StaticDataFiles.TryGetValue(normalizedPath, out var oldHash))
        {
            return false;
        }

        var currentHash = ComputeSha256Hex(filePath);
        return string.Equals(currentHash, oldHash, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNeverOverwritePath(string normalizedPath, bool genoaAlreadyPopulated)
    {
        if (normalizedPath.StartsWith("resourcepacks/genoa_cache/", StringComparison.Ordinal) ||
            normalizedPath.StartsWith("resourcepacks/java/1. minecraft/assets/", StringComparison.Ordinal))
        {
            return true;
        }

        if (genoaAlreadyPopulated && normalizedPath.StartsWith("resourcepacks/genoa/", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool IsNeverDeletePath(string normalizedPath)
        => normalizedPath.StartsWith("resourcepacks/genoa/", StringComparison.Ordinal) ||
           normalizedPath.StartsWith("resourcepacks/genoa_cache/", StringComparison.Ordinal) ||
           normalizedPath.StartsWith("resourcepacks/java/1. minecraft/assets/", StringComparison.Ordinal);

    private static int CleanupStaleVersionedMods(string targetStaticDataDir, HashSet<string> newFiles)
    {
        var modsDir = Path.Combine(targetStaticDataDir, "server_template_dir", "mods");
        if (!Directory.Exists(modsDir))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var file in Directory.EnumerateFiles(modsDir, "*.jar"))
        {
            var name = Path.GetFileName(file);
            if (!name.StartsWith("fountain-", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("solace-", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var relative = $"server_template_dir/mods/{name}";
            if (!newFiles.Contains(relative))
            {
                File.Delete(file);
                deleted++;
            }
        }

        return deleted;
    }

    private static bool IsUnsafeRelativePath(string normalizedPath)
        => string.IsNullOrWhiteSpace(normalizedPath) ||
           Path.IsPathRooted(normalizedPath) ||
           normalizedPath.Split('/').Any(segment => segment is "..");

    private static void PruneEmptyParentDirectories(string? directory, string stopAtRoot)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var rootFull = Path.GetFullPath(stopAtRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var rootPrefix = rootFull + Path.DirectorySeparatorChar;

        while (!string.IsNullOrEmpty(directory))
        {
            var directoryFull = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(directoryFull, rootFull, comparison) ||
                !directoryFull.StartsWith(rootPrefix, comparison))
            {
                break;
            }

            if (Directory.Exists(directoryFull) && !Directory.EnumerateFileSystemEntries(directoryFull).Any())
            {
                Directory.Delete(directoryFull);
                directory = Path.GetDirectoryName(directoryFull);
            }
            else
            {
                break;
            }
        }
    }
}
