using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Buildplate.Model;

namespace Solace.StaticData;

public readonly struct StaticBuidplate : IEquatable<StaticBuidplate>
{
    private readonly string _path;

    internal StaticBuidplate(string path)
    {
        _path = path;
    }

    public Guid Id => Guid.Parse(Path.GetFileNameWithoutExtension(_path));

    public Stream OpenRead()
        => File.OpenRead(_path);

    public BuildplateMetadataV2? ReadMetadata()
    {
        try
        {
            using var zip = ZipFile.OpenRead(_path);
            var entry = zip.GetEntry(WorldData.MetadataFileName);
            if (entry is null)
            {
                return null;
            }

            using var stream = entry.Open();
            using var reader = new StreamReader(stream);
            return WorldData.LoadMetadata(reader.ReadToEnd(), NullLogger.Instance);
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    public bool TryGetInfo([NotNullWhen(true)] out StaticBuidplateInfo? info)
    {
        var metadata = ReadMetadata();
        if (metadata?.Name is not null)
        {
            info = new StaticBuidplateInfo(metadata.Name, metadata.RequiredLevel);
            return true;
        }

        var infoFile = Path.Combine(Path.GetDirectoryName(_path)!, Path.GetFileNameWithoutExtension(_path) + ".info");

        try
        {
            info = JsonSerializer.Deserialize(File.ReadAllText(infoFile), AppJsonContext.Default.StaticBuidplateInfo);
            return true;
        }
        catch (FileNotFoundException)
        {
            info = default;
            return false;
        }
    }

    public StaticBuidplateInfo GetInfo()
    {
        if (TryGetInfo(out var info))
        {
            return info.Value;
        }

        throw new FileNotFoundException($"No metadata name or .info sidecar found for buildplate '{_path}'.");
    }

    public bool Equals(StaticBuidplate other)
        => _path == other._path;

    public override bool Equals(object? obj)
        => obj is StaticBuidplate other && Equals(other);

    public override int GetHashCode()
        => _path.GetHashCode(StringComparison.Ordinal);

    public static bool operator ==(StaticBuidplate left, StaticBuidplate right)
        => left.Equals(right);

    public static bool operator !=(StaticBuidplate left, StaticBuidplate right)
        => !(left == right);
}
