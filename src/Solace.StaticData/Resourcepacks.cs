namespace Solace.StaticData;

public sealed class Resourcepacks
{
    public string GenoaDirectory { get; }

    public string GenoaCacheDirectory { get; }

    public string? GenoaResourcepackPath { get; }

    public string? GenoaResourcepackName => field ??= GenoaResourcepackPath is null ? null : Path.GetFileNameWithoutExtension(GenoaResourcepackPath);

    internal Resourcepacks(string dir)
    {
        GenoaDirectory = Path.Combine(dir, "genoa");
        GenoaCacheDirectory = Path.Combine(dir, "genoa_cache");

        if (Directory.Exists(GenoaDirectory))
        {
            var files = Directory.GetFiles(GenoaDirectory, "*", SearchOption.TopDirectoryOnly);

            if (files.Length > 0)
            {
                GenoaResourcepackPath = files[0];
            }
        }
    }

    public string GetCachedResourcepackPath(Guid id)
        => Path.Combine(GenoaCacheDirectory, id.ToString());

    public string? FindResourcepackPath(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        if (name.Contains('/') || name.Contains('\\') || name.Contains("..", StringComparison.Ordinal) || name.Contains('\0'))
        {
            return null;
        }

        if (Guid.TryParse(name, out var cachedId))
        {
            var cachedPath = GetCachedResourcepackPath(cachedId);
            if (File.Exists(cachedPath))
            {
                return cachedPath;
            }
        }
        else
        {
            var cacheRoot = Path.GetFullPath(GenoaCacheDirectory);
            var cacheRootWithSep = cacheRoot.EndsWith(Path.DirectorySeparatorChar)
                ? cacheRoot
                : cacheRoot + Path.DirectorySeparatorChar;
            var candidatePath = Path.GetFullPath(Path.Combine(cacheRoot, name));

            if (candidatePath.StartsWith(cacheRootWithSep, StringComparison.Ordinal) && File.Exists(candidatePath))
            {
                return candidatePath;
            }
        }

        if (string.Equals(GenoaResourcepackName, name, StringComparison.OrdinalIgnoreCase))
        {
            return GenoaResourcepackPath;
        }

        return null;
    }
}
