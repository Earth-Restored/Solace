using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Solace.Common;
using Solace.Common.Utils;
using static Solace.Buildplate.Model.WorldData.Logs;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed partial record class WorldData(
    byte[] ServerData,
    int Size,
    int Offset,
    bool Night,
    string? Name = null,
    int? RequiredLevel = null,
    AdventureMetadata? Adventure = null,
    string? AdventureLogicJson = null
)
{
    public const string MetadataFileName = "buildplate_metadata.json";
    public const string AdventureLogicFileName = "adventure_logic.json";
    private const long MaxZipEntryBytes = 16L * 1024 * 1024;
    private const long MaxZipTotalBytes = 32L * 1024 * 1024;

    public static async Task<WorldData?> LoadFromZipAsync(Stream stream, ILogger logger, CancellationToken cancellationToken = default)
    {
        Dictionary<string, byte[]> worldFileContents = [with(StringComparer.Ordinal)];

        var parts = new Range[3];
        long totalDecompressedBytes = 0;

        try
        {
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read, true))
            {
                var buffer = new byte[8192];
                foreach (var entry in zip.Entries)
                {
                    if (entry.IsDirectory)
                    {
                        continue;
                    }

                    var entryPath = entry.FullName.AsSpan().Trim(['/', '\\']);

                    if (entryPath is not MetadataFileName and not AdventureLogicFileName)
                    {
                        parts.AsSpan().Clear();
                        var partCount = entryPath.SplitAny(parts, ['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

                        if (partCount != 2)
                        {
                            continue;
                        }

                        if (entryPath[parts[0]] is not ("region" or "entities"))
                        {
                            continue;
                        }

                        if (entryPath[parts[1]] is not ("r.0.0.mca" or "r.0.-1.mca" or "r.-1.0.mca" or "r.-1.-1.mca"))
                        {
                            continue;
                        }
                    }

                    var normalizedPath = entryPath.ToString();
                    using (var entryStream = await entry.OpenAsync(cancellationToken))
                    using (var memoryStream = new MemoryStream())
                    {
                        long entryBytes = 0;
                        while (true)
                        {
                            var bytesRead = await entryStream.ReadAsync(buffer, cancellationToken);
                            if (bytesRead == 0)
                            {
                                break;
                            }

                            entryBytes += bytesRead;
                            totalDecompressedBytes += bytesRead;
                            if (entryBytes > MaxZipEntryBytes || totalDecompressedBytes > MaxZipTotalBytes)
                            {
                                return null;
                            }

                            memoryStream.Write(buffer, 0, bytesRead);
                        }

                        worldFileContents[normalizedPath] = memoryStream.ToArray();
                    }
                }
            }
        }
        catch (IOException exception)
        {
            LogWorldFileReadError(logger, exception);
            return null;
        }

        byte[] serverData;
        try
        {
            using (var zipStream = new MemoryStream())
            {
                using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
                {
                    foreach (var dirName in (IEnumerable<string>)["region", "entities"])
                    {
                        foreach (var fileName in (IEnumerable<string>)["r.0.0.mca", "r.0.-1.mca", "r.-1.0.mca", "r.-1.-1.mca"])
                        {
                            var filePath = $"{dirName}/{fileName}";

                            if (!worldFileContents.TryGetValue(filePath, out var data))
                            {
                                LogWorldFileFileMissing(logger, filePath);
                                return null;
                            }

                            var entry = zip.CreateEntry(filePath, CompressionLevel.SmallestSize);
                            using (var entryStream = await entry.OpenAsync(cancellationToken))
                            {
                                entryStream.Write(data);
                            }
                        }
                    }
                }

                serverData = zipStream.ToArray();
            }
        }
        catch (IOException exception)
        {
            LogServerDataPrepareError(logger, exception);
            return null;
        }

        var buildplateMetadataFileData = worldFileContents.GetValueOrDefault(MetadataFileName);
        var buildplateMetadataString = buildplateMetadataFileData is not null
            ? Encoding.UTF8.GetString(buildplateMetadataFileData)
            : null;

        var adventureLogicFileData = worldFileContents.GetValueOrDefault(AdventureLogicFileName);
        var adventureLogicJson = adventureLogicFileData is not null
            ? Encoding.UTF8.GetString(adventureLogicFileData)
            : null;

        return WorldData.Load(serverData, buildplateMetadataString, adventureLogicJson, logger);
    }

    public static WorldData? Load(byte[] serverData, string? buildplateMetadataString, ILogger logger)
        => Load(serverData, buildplateMetadataString, null, logger);

    public static WorldData? Load(byte[] serverData, string? buildplateMetadataString, string? adventureLogicJson, ILogger logger)
    {
        var metadata = LoadMetadata(buildplateMetadataString, logger);
        if (metadata is null)
        {
            return null;
        }

        return new WorldData(
            serverData,
            metadata.Size,
            metadata.Offset,
            metadata.Night,
            metadata.Name,
            metadata.RequiredLevel,
            metadata.Adventure,
            adventureLogicJson
        );
    }

    public static BuildplateMetadataV2? LoadMetadata(string? metadataJson, ILogger logger)
    {
        int size;
        int offset;
        bool night;
        string? name = null;
        int? requiredLevel = null;
        AdventureMetadata? adventure = null;

        try
        {
            if (metadataJson is null)
            {
                LogNoBuildplateMetadataFile(logger);
                size = 16;
                offset = 63;
                night = false;
            }
            else
            {
                var buildplateMetadataVersion = JsonSerializer.Deserialize(metadataJson, AppJsonContext.Default.BuildplateMetadataVersion);

                if (buildplateMetadataVersion is null)
                {
                    LogInvalidBuildplateMetadata(logger);
                    return null;
                }

                switch (buildplateMetadataVersion.Version)
                {
                    case 1:
                        {
                            var buildplateMetadata = JsonSerializer.Deserialize(metadataJson, AppJsonContext.Default.BuildplateMetadataV1);

                            if (buildplateMetadata is null)
                            {
                                LogInvalidBuildplateMetadata(logger);
                                return null;
                            }

                            size = buildplateMetadata.Size;
                            offset = buildplateMetadata.Offset;
                            night = buildplateMetadata.Night;
                        }

                        break;
                    case 2:
                        {
                            var buildplateMetadata = JsonSerializer.Deserialize(metadataJson, AppJsonContext.Default.BuildplateMetadataV2);

                            if (buildplateMetadata is null)
                            {
                                LogInvalidBuildplateMetadata(logger);
                                return null;
                            }

                            size = buildplateMetadata.Size;
                            offset = buildplateMetadata.Offset;
                            night = buildplateMetadata.Night;
                            name = buildplateMetadata.Name;
                            requiredLevel = buildplateMetadata.RequiredLevel;
                            adventure = buildplateMetadata.Adventure;
                        }

                        break;
                    default:
                        {
                            LogUnsupportedBuildplateMetadataVersion(logger, buildplateMetadataVersion.Version);
                            return null;
                        }
                }
            }
        }
        catch (Exception exception)
        {
            LogBuildplateMetadataReadError(logger, exception);
            return null;
        }

        if (size is not 4 and not 8 and not 16 and not 32)
        {
            LogInvalidBuildplateSite(logger, size);
            return null;
        }

        return new BuildplateMetadataV2(size, offset, night, name, requiredLevel, adventure);
    }

    public static void WriteMetadata(Stream stream, BuildplateMetadataV1 data)
        => WriteMetadata(stream, new BuildplateMetadataV2(data.Size, data.Offset, data.Night));

    public static void WriteMetadata(Stream stream, BuildplateMetadataV2 data)
    {
        var versionData = new BuildplateMetadataVersion(2);

        if (JsonSerializer.SerializeToNode(versionData, AppJsonContext.Default.BuildplateMetadataVersion) is not JsonObject versionNode ||
            JsonSerializer.SerializeToNode(data, AppJsonContext.Default.BuildplateMetadataV2) is not JsonObject v2Node)
        {
            throw new InvalidOperationException("Failed to serialize metadata records to JsonNodes.");
        }

        var combinedObject = new JsonObject();

        foreach (var property in versionNode)
        {
            combinedObject.Add(property.Key, property.Value?.DeepClone());
        }

        foreach (var property in v2Node)
        {
            combinedObject.Add(property.Key, property.Value?.DeepClone());
        }

        using var writer = new Utf8JsonWriter(stream);
        combinedObject.WriteTo(writer);
    }

    // LoggerMessage doesn't work in records???
    internal static partial class Logs
    {
        [LoggerMessage(Level = LogLevel.Error, Message = "Could not read world file")]
        internal static partial void LogWorldFileReadError(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Error, Message = "World file is missing file '{FilePath}'")]
        internal static partial void LogWorldFileFileMissing(ILogger logger, string FilePath);

        [LoggerMessage(Level = LogLevel.Error, Message = "Could not prepare server data")]
        internal static partial void LogServerDataPrepareError(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Warning, Message = $"World file does not contain {MetadataFileName}, using default values")]
        internal static partial void LogNoBuildplateMetadataFile(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "Invalid buildplate metadata")]
        internal static partial void LogInvalidBuildplateMetadata(ILogger logger);

        [LoggerMessage(Level = LogLevel.Error, Message = "Unsupported buildplate metadata version {Version}")]
        internal static partial void LogUnsupportedBuildplateMetadataVersion(ILogger logger, int Version);

        [LoggerMessage(Level = LogLevel.Error, Message = "Could not read buildplate metadata file")]
        internal static partial void LogBuildplateMetadataReadError(ILogger logger, Exception exception);

        [LoggerMessage(Level = LogLevel.Error, Message = "Invalid buildplate size {Size}, must be on of: 4, 8, 16, 32")]
        internal static partial void LogInvalidBuildplateSite(ILogger logger, int Size);
    }
}