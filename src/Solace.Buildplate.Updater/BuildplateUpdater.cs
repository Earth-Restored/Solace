using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using BitcoderCZ.IO;
using Cyotek.Data.Nbt;
using Cyotek.Data.Nbt.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Solace.Buildplate.Common;
using Solace.Buildplate.Model;
using Solace.Common;
using Solace.Common.Utils;

namespace Solace.Buildplate.Updater;

internal sealed partial class BuildplateUpdater : IDisposable
{
    // todo: configurable
    private static readonly string[] Mods = ["fabric-api-*.jar", "ferritecore-*-fabric.jar", "fountain-*.jar", "lithium-fabric-mc*.jar", "modernfix-fabric-*.jar"];

    // todo: configurable
    // todo: optimize
    private static readonly string[] DefaultJavaOptions = ["-Xms256M", "-Xmx1G", "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=200", "-XX:+UnlockExperimentalVMOptions", "-XX:+DisableExplicitGC", "-XX:G1NewSizePercent=20", "-XX:G1MaxNewSizePercent=30", "-XX:G1HeapRegionSize=4M", "-XX:G1ReservePercent=15", "-XX:G1HeapWastePercent=5", "-XX:G1MixedGCCountTarget=4", "-XX:InitiatingHeapOccupancyPercent=15", "-XX:G1MixedGCLiveThresholdPercent=90", "-XX:G1RSetUpdatingPauseTimePercent=5", "-XX:SurvivorRatio=32", "-XX:MaxTenuringThreshold=1", "-XX:+PerfDisableSharedMem", "-XX:MaxMetaspaceSize=192M", "-XX:MaxDirectMemorySize=128M", "-Xss256k"];

    // todo: configurable
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    private readonly SemaphoreSlim _convertLock = new(1, 1);

    private readonly AbsoluteDirectory _staticDataPath;
    private readonly string? _configuredTempDirectory;
    private readonly string? _configuredJavaExe;
    private readonly string[] _javaOptions;

    private readonly ILogger<BuildplateUpdater> _logger;

    private AbsoluteDirectory? _serverDirectory;

    private AbsoluteDirectory? _worldDirectory;

    private AbsoluteFile? _serverJar;

    private AbsoluteFile? _templateLevelDat;

    private AbsoluteFile? _levelDat;

    private string? _javaExe;

    public BuildplateUpdater(IConfiguration configuration, ILogger<BuildplateUpdater> logger)
    {
        _staticDataPath = new AbsoluteDirectory(Path.GetFullPath(configuration["StaticDataPath"]!));
        _configuredTempDirectory = configuration["TempDirectory"];
        _configuredJavaExe = configuration["JavaExecutable"];
        var configuredOptions = configuration["JavaOptions"];
        _javaOptions = string.IsNullOrWhiteSpace(configuredOptions)
            ? DefaultJavaOptions
            : configuredOptions.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _logger = logger;
    }

    [MemberNotNullWhen(true, nameof(_serverDirectory), nameof(_worldDirectory), nameof(_serverJar), nameof(_templateLevelDat), nameof(_levelDat), nameof(_javaExe))]
    private bool Initialized { get; set; }

    public async Task<bool> InitializeAsync(CancellationToken cancellationToken = default)
    {
        var tempDirectory = string.IsNullOrWhiteSpace(_configuredTempDirectory)
            ? new RelativeDirectory("tmp").ToAbsolute()
            : new AbsoluteDirectory(Path.GetFullPath(_configuredTempDirectory));
        if (tempDirectory.Exists)
        {
            tempDirectory.Delete(recursive: true);
        }

        tempDirectory.Create();

        _serverDirectory = tempDirectory.CreateSubdirectory("server");

        // eula acceptance verified in Program.Main
        await (_serverDirectory / new RelativeFile("eula.txt")).WriteAllTextAsync("eula=true", cancellationToken);

        var staticDataServer = _staticDataPath / "server_template_dir";

        if (!File.TryFindCompatibleFile(staticDataServer.Value, Buildplate.Common.Constants.GameVersion, "server-{{version}}.jar", out var serverJarPath))
        {
            LogServerJarNotFound();
            return false;
        }

        _serverJar = _serverDirectory / new RelativeFile(Path.GetFileName(serverJarPath));

        File.Copy(serverJarPath, _serverJar.Value, true);

        var modsDirectory = _serverDirectory.CreateSubdirectory("mods");

        (staticDataServer / "mods").CopyFilesTo(modsDirectory, Mods, overwrite: false);

        _worldDirectory = _serverDirectory.CreateSubdirectory("world");

        // same for all buildplate, create once and copy
        _templateLevelDat = _serverDirectory / new RelativeFile("level.dat");
        _levelDat = _worldDirectory / new RelativeFile("level.dat");

        var levelDatTag = LevelDatUtils.Create(false, false, 0);
        using (var fs = new FileStream(_templateLevelDat.Value, FileMode.Create, FileAccess.Write, FileShare.Read))
        using (var gzs = new GZipStream(fs, CompressionLevel.Optimal))
        {
            var writer = new BinaryTagWriter(gzs);
            writer.WriteStartDocument();
            writer.WriteStartTag(null, TagType.Compound);
            writer.WriteTag(levelDatTag);
            writer.WriteEndTag();
            writer.WriteEndDocument();
            writer.Close();
        }

        var serverPropertiesFile = _serverDirectory / new RelativeFile("server.properties");
        var staticDataserverPropertiesFile = staticDataServer / new RelativeFile("server.properties");
        if (staticDataserverPropertiesFile.Exists)
        {
            staticDataserverPropertiesFile.CopyTo(serverPropertiesFile, true);
        }
        else
        {
            serverPropertiesFile.Create();
        }

        var serverProperties = await ServerProperties.LoadAsync(serverPropertiesFile, cancellationToken);

        serverProperties["function-permission-level"] = "0";
        serverProperties["enable-command-block"] = "false";
        serverProperties["allow-nether"] = "false";
        serverProperties["server-ip"] = "127.0.0.1";

        await serverProperties.SaveAsync(serverPropertiesFile, cancellationToken);

        _javaExe = JavaLocator.Locate(_logger, _configuredJavaExe);

        CopyFolder(Path.Combine(".fabric", "server"));
        CopyFolder("libraries");
        CopyFolder("versions");
        CopyFolder("config");

        Initialized = true;

        return true;

        void CopyFolder(string path)
        {
            Debug.Assert(_serverDirectory is not null);
            var target = _serverDirectory / path;
            target.Create();
            (staticDataServer / path).CopyContentsTo(target, true, true);
        }
    }

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    public async Task<Stream?> UpdateAsync(Stream worldZipData, CancellationToken cancellationToken = default)
    {
        // todo: detect if any updates are queued, and if so, reuse the server - https://modrinth.com/mod/multiworld

        // convert only 1 buildplate at a time, don't want multiple java server instances
        // not worth it to keep 1 server running and update in multiple dimensions, since this runs only at first startup and when user imports a buildplate

        await _convertLock.WaitAsync(cancellationToken);

        try
        {
            if (!Initialized)
            {
                if (!await InitializeAsync(cancellationToken))
                {
                    return null;
                }
            }

            Debug.Assert(Initialized);

            _worldDirectory.Delete(true);
            _worldDirectory.Create();

            using (var worldZip = new ZipArchive(worldZipData, ZipArchiveMode.Read, leaveOpen: true))
            {
                await ExtractWorldZipSafelyAsync(worldZip, _worldDirectory.Value, cancellationToken);
            }

            var metadata = WorldData.LoadMetadata(await (_worldDirectory / new RelativeFile("buildplate_metadata.json")).ReadAllTextAsync(cancellationToken), _logger);

            if (metadata is null)
            {
                return null;
            }

            _templateLevelDat.CopyTo(_levelDat, true);

            using var serverProcess = new Process()
            {
                StartInfo = new ProcessStartInfo(_javaExe, [.. _javaOptions, "-jar", _serverJar.Value, "--nogui"])
                {
                    KillOnParentExit = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardInput = true,
                    WorkingDirectory = _serverDirectory.Value,
                },
            };

            var serverStarted = new TaskCompletionSource();
            var chunksForceLoaded = new TaskCompletionSource();
            serverProcess.OutputDataReceived += (sender, e) =>
            {
                if (string.IsNullOrEmpty(e.Data))
                {
                    return;
                }

                // Console.WriteLine($"[java] {e.Data}");

                if (Common.Constants.GetServerStartedRegex().IsMatch(e.Data))
                {
                    serverStarted.TrySetResult();
                }

                var forceLoadMarkedMatch = GetChunksLoadedRegex().Match(e.Data);

                if (forceLoadMarkedMatch.Success)
                {
                    var x1 = int.Parse(forceLoadMarkedMatch.Groups["x1"].Value, CultureInfo.InvariantCulture);
                    var y1 = int.Parse(forceLoadMarkedMatch.Groups["y1"].Value, CultureInfo.InvariantCulture);
                    var x2 = int.Parse(forceLoadMarkedMatch.Groups["x2"].Value, CultureInfo.InvariantCulture);
                    var y2 = int.Parse(forceLoadMarkedMatch.Groups["y2"].Value, CultureInfo.InvariantCulture);

                    var minChunk = -metadata.Size >> 4;
                    var maxChunk = metadata.Size >> 4;

                    if (x1 == minChunk && y1 == minChunk && x2 == maxChunk && y2 == maxChunk)
                    {
                        chunksForceLoaded.TrySetResult();
                    }
                }
            };

            LogServerStarting();

            try
            {
                serverProcess.Start();

                serverProcess.BeginOutputReadLine();

                await SendCommandAsync($"/tick freeze");

                await serverStarted.Task.WaitAsync(StartTimeout, cancellationToken);

                LogServerStarted();

                await Task.Delay(500, cancellationToken);

                await SendCommandAsync($"/forceload add {-metadata.Size} {-metadata.Size} {metadata.Size} {metadata.Size}");

                await chunksForceLoaded.Task.WaitAsync(LoadTimeout, cancellationToken);

                LogChunksLoaded();

                await Task.Delay(1000, cancellationToken);

                await SendCommandAsync("/stop");

                await serverProcess.WaitForExitAsync(StopTimeout, cancellationToken);

                LogServerStopped();
            }
            finally
            {
                try
                {
                    if (!serverProcess.HasExited)
                    {
                        serverProcess.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Process was never started or already exited.
                }
            }

            var resultFs = new MemoryStream();
            using (var result = new ZipArchive(resultFs, ZipArchiveMode.Create, leaveOpen: true))
            {
                await result.CreateEntryFromFileAsync(Path.Combine(_worldDirectory.Value, WorldData.MetadataFileName), WorldData.MetadataFileName, cancellationToken);

                var adventureLogicPath = Path.Combine(_worldDirectory.Value, WorldData.AdventureLogicFileName);
                if (File.Exists(adventureLogicPath))
                {
                    await result.CreateEntryFromFileAsync(adventureLogicPath, WorldData.AdventureLogicFileName, cancellationToken);
                }

                foreach (var file in (_worldDirectory / "region").EnumerateFiles(SearchOption.TopDirectoryOnly))
                {
                    await result.CreateEntryFromFileAsync(file.Value, $"region/{file.Name}", cancellationToken);
                }

                foreach (var file in (_worldDirectory / "entities").EnumerateFiles(SearchOption.TopDirectoryOnly))
                {
                    await result.CreateEntryFromFileAsync(file.Value, $"entities/{file.Name}", cancellationToken);
                }
            }

            resultFs.Position = 0;
            return resultFs;

            async Task SendCommandAsync(string command)
            {
                await serverProcess.StandardInput.WriteLineAsync(command);
                await serverProcess.StandardInput.FlushAsync(cancellationToken);
            }
        }
        finally
        {
            _convertLock.Release();
        }
    }

    public void Dispose()
        => _convertLock.Dispose();

    private const long MaxWorldZipExtractedBytes = 64L * 1024 * 1024;
    private const int MaxWorldZipEntries = 128;

    internal static async Task ExtractWorldZipSafelyAsync(ZipArchive worldZip, string destinationDirectory, CancellationToken cancellationToken)
    {
        var fullDestination = Path.GetFullPath(destinationDirectory);
        var fullDestinationWithSep = fullDestination.EndsWith(Path.DirectorySeparatorChar)
            ? fullDestination
            : fullDestination + Path.DirectorySeparatorChar;

        long totalBytes = 0;
        var entryCount = 0;
        var buffer = new byte[81920];

        foreach (var entry in worldZip.Entries)
        {
            entryCount++;
            if (entryCount > MaxWorldZipEntries)
            {
                throw new InvalidDataException("World archive exceeds the maximum allowed entry count.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var normalizedName = entry.FullName.Replace('\\', '/');
            if (!IsAllowedWorldEntryPath(normalizedName))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullDestination, normalizedName));
            if (!targetPath.StartsWith(fullDestinationWithSep, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"World archive entry '{entry.FullName}' resolves outside the target directory.");
            }

            var parentDirectory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            await using var entryStream = entry.Open();
            await using var outputStream = File.Create(targetPath);
            int bytesRead;
            while ((bytesRead = await entryStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                totalBytes += bytesRead;
                if (totalBytes > MaxWorldZipExtractedBytes)
                {
                    throw new InvalidDataException("World archive exceeds the maximum allowed uncompressed size.");
                }

                await outputStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }
        }
    }

    internal static bool IsAllowedWorldEntryPath(string normalizedPath)
    {
        if (normalizedPath is WorldData.MetadataFileName or WorldData.AdventureLogicFileName)
        {
            return true;
        }

        return GetAllowedRegionEntryRegex().IsMatch(normalizedPath);
    }

    [GeneratedRegex(@"^(region|entities)/r\.-?\d+\.-?\d+\.mca$", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 200)]
    private static partial Regex GetAllowedRegionEntryRegex();

    [GeneratedRegex(@"Marked \d+ chunks in [\w:]+ from \[(?<x1>-?\d+),\s*(?<y1>-?\d+)\] to \[(?<x2>-?\d+),\s*(?<y2>-?\d+)\] to be force loaded", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 200)]
    internal static partial Regex GetChunksLoadedRegex();

    [LoggerMessage(Level = LogLevel.Critical, Message = "Server jar not found")]
    private partial void LogServerJarNotFound();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server starting")]
    private partial void LogServerStarting();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server started")]
    private partial void LogServerStarted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Chunks loaded")]
    private partial void LogChunksLoaded();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server stopped")]
    private partial void LogServerStopped();
}
