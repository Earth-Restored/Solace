using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using BitcoderCZ.IO;
using Cyotek.Data.Nbt;
using Cyotek.Data.Nbt.Serialization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Solace.Buildplate.Common;
using Solace.Common;
using Solace.Common.Utils;
using static Solace.Buildplate.Common.Constants;

namespace Solace.Buildplate.ServerSetup;

internal sealed partial class SetupService : IDisposable
{
    private static readonly Version MinFabricLoaderVersion = new(0, 20, 1);
    private const string FabricInstallerVersion = "1.1.2";

    private static readonly (string Name, string Pattern)[] Mods =
    [
        ("fabric-api", "fabric-api-*.jar"),
        ("ferrite-core", "ferritecore-*-fabric.jar"),
        ("lithium", "lithium-fabric-mc*.jar"),
        ("modernfix", "modernfix-fabric-*.jar"),
    ];

    // todo: configurable
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes(30); // needs to download files, user could have really slow internet
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(15);

    // todo: configurable
    // todo: optimize
    private static readonly string[] DefaultJavaOptions = ["-Xms256M", "-Xmx1G", "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=200", "-XX:+UnlockExperimentalVMOptions", "-XX:+DisableExplicitGC", "-XX:G1NewSizePercent=20", "-XX:G1MaxNewSizePercent=30", "-XX:G1HeapRegionSize=4M", "-XX:G1ReservePercent=15", "-XX:G1HeapWastePercent=5", "-XX:G1MixedGCCountTarget=4", "-XX:InitiatingHeapOccupancyPercent=15", "-XX:G1MixedGCLiveThresholdPercent=90", "-XX:G1RSetUpdatingPauseTimePercent=5", "-XX:SurvivorRatio=32", "-XX:MaxTenuringThreshold=1", "-XX:+PerfDisableSharedMem", "-XX:MaxMetaspaceSize=192M", "-XX:MaxDirectMemorySize=128M", "-Xss256k"];

    private readonly HttpClient _httpClient;
    private readonly AbsoluteDirectory _serverDirectory;
    private readonly AbsoluteDirectory _modsDirectory;
    private readonly string? _configuredJavaExe;
    private readonly string[] _javaOptions;
    private readonly ILogger<SetupService> _logger;

    public SetupService(IConfiguration configuration, ILogger<SetupService> logger)
    {
        _httpClient = new HttpClient();
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"Earth-Restored-Solace/{Assembly.GetExecutingAssembly().GetName().Version}");

        var staticDataPath = Path.GetFullPath(configuration["StaticDataPath"]!);

        _serverDirectory = new AbsoluteDirectory(Path.Combine(staticDataPath, "server_template_dir"));
        _modsDirectory = _serverDirectory.CreateSubdirectory("mods");
        _configuredJavaExe = configuration["JavaExecutable"];
        var configuredOptions = configuration["JavaOptions"];
        _javaOptions = string.IsNullOrWhiteSpace(configuredOptions)
            ? DefaultJavaOptions
            : configuredOptions.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        _logger = logger;
    }

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    public async Task SetupAsync(CancellationToken cancellationToken = default)
    {
        Process? serverProcess = null;
        try
        {
            var serverJar = await SetupServer(cancellationToken);

            foreach (var (modName, modPattern) in Mods)
            {
                var modFile = _modsDirectory.EnumerateFiles(SearchOption.TopDirectoryOnly, modPattern).FirstOrDefault();

                if (modFile is not null)
                {
                    LogModFileFound(modFile.Value);
                    continue;
                }

                if (!await DownloadModAsync(modName, cancellationToken))
                {
                    throw new InvalidOperationException($"Failed to download required mod '{modName}'.");
                }
            }

            // eula acceptance verified in Program.Main
            await (_serverDirectory / new RelativeFile("eula.txt")).WriteAllTextAsync("eula=true", cancellationToken);

            var preDownloadedFile = _serverDirectory / new RelativeFile(".preDownloadDone");

            if (preDownloadedFile.Exists &&
                (_serverDirectory / "libraries").Exists &&
                (_serverDirectory / "versions" / GameVersion.ToString()).Exists &&
                (_serverDirectory / ".fabric").Exists)
            {
                LogServerPreDownloaded();
            }
            else
            {
                LogServerPreDownloading();

                // dissables spawn region
                var worldDirectory = _serverDirectory.CreateSubdirectory("world");
                var levelDatTag = LevelDatUtils.Create(false, false, 0);
                using (var fs = new FileStream(Path.Combine(worldDirectory.Value, "level.dat"), FileMode.Create, FileAccess.Write, FileShare.Read))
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

                // copy solace mod out
                foreach (var solaceModFile in _modsDirectory.EnumerateFiles(SearchOption.TopDirectoryOnly, "solace-*.jar"))
                {
                    solaceModFile.MoveTo(_serverDirectory, true);
                }

                var javaExe = JavaLocator.Locate(_logger, _configuredJavaExe);

                serverProcess = new Process()
                {
                    StartInfo = new ProcessStartInfo(javaExe, [.. _javaOptions, "-jar", serverJar.Value, "--nogui"])
                    {
                        KillOnParentExit = true,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardInput = true,
                        WorkingDirectory = _serverDirectory.Value,
                    },
                    EnableRaisingEvents = true,
                };

                var serverStarted = new TaskCompletionSource();
                serverProcess.OutputDataReceived += (sender, e) =>
                {
                    if (string.IsNullOrEmpty(e.Data))
                    {
                        return;
                    }

                    Console.WriteLine($"[server] {e.Data}");

                    if (GetServerStartedRegex().IsMatch(e.Data))
                    {
                        serverStarted.TrySetResult();
                    }
                };

                serverProcess.Exited += (sender, e) =>
                {
                    serverStarted.TrySetResult();
                };

                LogServerStarting();

                serverProcess.Start();

                serverProcess.BeginOutputReadLine();

                await serverStarted.Task.WaitAsync(StartTimeout, cancellationToken);
                if (serverProcess.HasExited)
                {
                    LogServerStoppedError(serverProcess.ExitCode);
                    throw new InvalidOperationException($"Minecraft server exited unexpectedly with code {serverProcess.ExitCode}.");
                }

                LogServerStarted();

                await serverProcess.StandardInput.WriteLineAsync("/stop");
                await serverProcess.StandardInput.FlushAsync(cancellationToken);

                await serverProcess.WaitForExitAsync(StopTimeout, cancellationToken);

                if (serverProcess.ExitCode != 0)
                {
                    LogServerStoppedError(serverProcess.ExitCode);
                    throw new InvalidOperationException($"Minecraft server exited with non-zero code {serverProcess.ExitCode}.");
                }

                LogServerStopped();

                preDownloadedFile.Create();
            }

            // copy solace mod in
            foreach (var solaceModFile in _serverDirectory.EnumerateFiles(SearchOption.TopDirectoryOnly, "solace-*.jar"))
            {
                solaceModFile.MoveTo(_modsDirectory, true);
            }

            // cleanup
            (_serverDirectory / "world").SafeDelete(recursive: true);
            (_serverDirectory / "logs").SafeDelete(recursive: true);
            (_serverDirectory / new RelativeFile("banned-ips.json")).Delete();
            (_serverDirectory / new RelativeFile("banned-players.json")).Delete();
            (_serverDirectory / new RelativeFile("eula.txt")).Delete();
            (_serverDirectory / new RelativeFile("ops.json")).Delete();
            (_serverDirectory / new RelativeFile("usercache.json")).Delete();
            (_serverDirectory / new RelativeFile("whitelist.json")).Delete();

            LogSetupDone();
        }
        finally
        {
            serverProcess?.Dispose();
        }
    }

    public void Dispose()
        => _httpClient.Dispose();

    private async Task<AbsoluteFile> SetupServer(CancellationToken cancellationToken)
    {
        if (File.TryFindCompatibleFile(_serverDirectory.Value, GameVersion, "server-{{version}}.jar", out var serverJarPath))
        {
            if (TryGetFabricLoaderVersion(serverJarPath, out var installedLoaderVersion) &&
                installedLoaderVersion.Major == MinFabricLoaderVersion.Major &&
                installedLoaderVersion >= MinFabricLoaderVersion)
            {
                LogServerFileFound(serverJarPath, installedLoaderVersion);
                return new AbsoluteFile(serverJarPath);
            }

            LogServerFileOutdated(serverJarPath, installedLoaderVersion, MinFabricLoaderVersion);
        }

        // delete any incompatible or outdated files
        foreach (var file in _serverDirectory.EnumerateFiles(SearchOption.TopDirectoryOnly, "server-*.jar"))
        {
            try
            {
                file.Delete();
            }
            catch
            {
                // idc, TryFindCompatibleFile will use the new file anyway
            }
        }

        (_serverDirectory / new RelativeFile(".preDownloadDone")).SafeDelete();
        (_serverDirectory / ".fabric").SafeDelete(recursive: true);

        var serverFile = _serverDirectory / new RelativeFile($"server-{GameVersion}.jar");

        LogDownloadServerStart(MinFabricLoaderVersion);

        await DownloadFileAsync($"https://meta.fabricmc.net/v2/versions/loader/{GameVersion}/{MinFabricLoaderVersion}/{FabricInstallerVersion}/server/jar", serverFile, cancellationToken);

        LogDownloadServerDone();

        return serverFile;
    }

    internal static bool TryGetFabricLoaderVersion(string serverJarPath, [NotNullWhen(true)] out Version? loaderVersion)
    {
        loaderVersion = null;

        try
        {
            using var archive = ZipFile.OpenRead(serverJarPath);
            var entry = archive.GetEntry("install.properties");
            if (entry is null)
            {
                return false;
            }

            using var stream = entry.Open();
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                const string Prefix = "fabric-loader-version=";
                if (line.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    return Version.TryParse(line.AsSpan(Prefix.Length).Trim(), out loaderVersion);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            return false;
        }

        return false;
    }

    private async Task<bool> DownloadModAsync(string name, CancellationToken cancellationToken)
    {
        var versionsUrl = $"https://api.modrinth.com/v2/project/{name}/version?game_versions=[\"{GameVersion}\"]&loaders=[\"fabric\"]";
        var versionsResponse = await _httpClient.GetAsync(versionsUrl, cancellationToken);
        versionsResponse.EnsureSuccessStatusCode();

        var versions = await versionsResponse.Content.ReadFromJsonAsync(AppJsonContext.Default.ModrinthVersionArray, cancellationToken);

        if (versions is null or [])
        {
            LogModNoVersion(name, GameVersion);
            return false;
        }

        var latestVersion = versions[0];

        var primaryFile = latestVersion.Files.FirstOrDefault(file => file.Primary) ?? latestVersion.Files.FirstOrDefault(file => file.FileName.EndsWith(".jar", StringComparison.Ordinal));

        if (primaryFile is null)
        {
            LogModNoJar(name);
            return false;
        }

        LogModFoundVersion(name, latestVersion.VersionNumber);

        var safeFileName = Path.GetFileName(primaryFile.FileName);
        if (string.IsNullOrWhiteSpace(safeFileName)
            || !string.Equals(safeFileName, primaryFile.FileName, StringComparison.Ordinal)
            || !safeFileName.EndsWith(".jar", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Invalid mod filename '{primaryFile.FileName}' returned by Modrinth for '{name}'.");
        }

        if (!Uri.TryCreate(primaryFile.Url, UriKind.Absolute, out var downloadUri)
            || !string.Equals(downloadUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(downloadUri.Host, "cdn.modrinth.com", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Unexpected mod download URL '{primaryFile.Url}' for '{name}'.");
        }

        string? expectedSha512 = null;
        if (primaryFile.Hashes is not null && primaryFile.Hashes.TryGetValue("sha512", out var sha512Value) && !string.IsNullOrWhiteSpace(sha512Value))
        {
            expectedSha512 = sha512Value;
        }
        else
        {
            throw new InvalidOperationException($"Modrinth response for '{name}' did not include a sha512 hash.");
        }

        var destinationFile = _modsDirectory / new RelativeFile(safeFileName);

        await DownloadFileAsync(primaryFile.Url, destinationFile, cancellationToken, expectedSha512);

        LogModDownloadDone(name, destinationFile.Value);

        return true;
    }

    private async Task DownloadFileAsync(string requestUri, AbsoluteFile destinationFile, CancellationToken cancellationToken, string? expectedSha512 = null)
    {
        const int BufferSize = 1024 * 8; // 8 kb

        using var response = await _httpClient.GetAsync(requestUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength;
        var tempPath = $"{destinationFile.Value}.{Guid.NewGuid():N}.tmp";

        using var contentStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var hasher = expectedSha512 is not null ? IncrementalHash.CreateHash(HashAlgorithmName.SHA512) : null;

        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        long totalBytesRead = 0;
        int bytesRead;
        var lastLoggedPercentage = -1;

        try
        {
            await using (var fileStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: BufferSize, useAsync: true))
            {
                while ((bytesRead = await contentStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    hasher?.AppendData(buffer, 0, bytesRead);
                    totalBytesRead += bytesRead;

                    if (totalBytes.HasValue && totalBytes.Value > 0)
                    {
                        var currentPercentage = (int)((double)totalBytesRead / totalBytes.Value * 10); // update every 10 percent

                        if (currentPercentage != lastLoggedPercentage)
                        {
                            LogDownloadProgressWithTotal(totalBytesRead, totalBytes.Value, currentPercentage * 10);

                            lastLoggedPercentage = currentPercentage;
                        }
                    }
                    else
                    {
                        LogDownloadProgressWithoutTotal(totalBytesRead);
                    }
                }
            }

            if (hasher is not null && expectedSha512 is not null)
            {
                var actualSha512 = Convert.ToHexStringLower(hasher.GetHashAndReset());
                if (!CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(actualSha512),
                        System.Text.Encoding.ASCII.GetBytes(expectedSha512.Trim().ToLowerInvariant())))
                {
                    throw new InvalidOperationException($"SHA-512 hash mismatch for downloaded file '{destinationFile.Value}'.");
                }
            }

            System.IO.File.Move(tempPath, destinationFile.Value, overwrite: true);
        }
        catch
        {
            if (System.IO.File.Exists(tempPath))
            {
                try
                {
                    System.IO.File.Delete(tempPath);
                }
                catch
                {
                }
            }

            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    [JsonNamingPolicy(JsonKnownNamingPolicy.SnakeCaseLower)]
    internal sealed class ModrinthVersion
    {
        public required string Id { get; init; }

        public required string VersionNumber { get; init; }

        public required string[] GameVersions { get; init; }

        public required ModrinthFile[] Files { get; init; }
    }

    [JsonNamingPolicy(JsonKnownNamingPolicy.CamelCase)]
    internal sealed class ModrinthFile
    {
        public required string Url { get; init; }

        [JsonPropertyName("filename")]
        public required string FileName { get; init; }

        public required bool Primary { get; init; }

        public Dictionary<string, string>? Hashes { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Found fabric server: {Path} (Fabric Loader {LoaderVersion})")]
    private partial void LogServerFileFound(string Path, Version LoaderVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fabric server {Path} has outdated Fabric Loader {CurrentLoaderVersion} (minimum {MinLoaderVersion}), updating")]
    private partial void LogServerFileOutdated(string Path, Version? CurrentLoaderVersion, Version MinLoaderVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloading fabric server (Fabric Loader {LoaderVersion})")]
    private partial void LogDownloadServerStart(Version LoaderVersion);

    [LoggerMessage(Level = LogLevel.Information, Message = "Fabric server downloaded")]
    private partial void LogDownloadServerDone();

    [LoggerMessage(Level = LogLevel.Information, Message = "Found mod: {Path}")]
    private partial void LogModFileFound(string Path);

    [LoggerMessage(Level = LogLevel.Critical, Message = "No compatible version of {Name} found for Minecraft {MinecraftVersion}")]
    private partial void LogModNoVersion(string Name, Version MinecraftVersion);

    [LoggerMessage(Level = LogLevel.Critical, Message = "No jar file found for mod {Name}")]
    private partial void LogModNoJar(string Name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Found version {Version} of mod {Name}, downloading")]
    private partial void LogModFoundVersion(string Name, string Version);

    [LoggerMessage(Level = LogLevel.Information, Message = "Downloaded mod {Name} to {Path}")]
    private partial void LogModDownloadDone(string Name, string Path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Server files already pre downloaded")]
    private partial void LogServerPreDownloaded();

    [LoggerMessage(Level = LogLevel.Information, Message = "Running server to pre download files")]
    private partial void LogServerPreDownloading();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server starting")]
    private partial void LogServerStarting();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server started")]
    private partial void LogServerStarted();

    [LoggerMessage(Level = LogLevel.Information, Message = "Server stopped")]
    private partial void LogServerStopped();

    [LoggerMessage(Level = LogLevel.Critical, Message = "Server exited unexpectedly with code {Code}")]
    private partial void LogServerStoppedError(int Code);

    [LoggerMessage(Level = LogLevel.Information, Message = "Server setup finished")]
    private partial void LogSetupDone();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Downloaded {BytesRead}/{TotalBytes} bytes {Percentage}%")]
    private partial void LogDownloadProgressWithTotal(long BytesRead, long TotalBytes, int Percentage);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Downloaded {BytesRead} bytes")]
    private partial void LogDownloadProgressWithoutTotal(long BytesRead);
}
