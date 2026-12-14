using Solace.Cli.Models;

namespace Solace.Cli.Services;

internal static class StaticDataMerger
{
    public static StaticDataMergeResult Merge(
        string sourceStaticDataDir,
        string targetStaticDataDir,
        ReleaseManifest? oldManifest,
        ReleaseManifest newManifest,
        Action<int>? onTotalKnown = null,
        Action? onItemProcessed = null)
    {
        Directory.CreateDirectory(targetStaticDataDir);

        var copied = 0;
        var deleted = 0;
        var preserved = 0;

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

        foreach (var relPath in newFiles)
        {
            try
            {
                var normalized = relPath.Replace('\\', '/').TrimStart('/');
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

                File.Copy(source, destination, overwrite: true);
                copied++;
            }
            finally
            {
                onItemProcessed?.Invoke();
            }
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

        return new StaticDataMergeResult(copied, deleted, preserved);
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
