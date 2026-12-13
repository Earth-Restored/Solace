using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Solace.Cli.Models;
using Spectre.Console;

namespace Solace.Cli.Services;

internal static class UpdateService
{
    private const string GitHubRepo = "Earth-Restored/Solace";
    private const string ReleaseManifestFileName = "release.json";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    public static string GetCurrentRid()
    {
        var metadata = typeof(UpdateService).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(assembly => string.Equals(assembly.Key, "SolaceRid", StringComparison.Ordinal))
            ?.Value;

        if (!string.IsNullOrWhiteSpace(metadata))
        {
            return metadata;
        }

        if (OperatingSystem.IsWindows())
        {
            return RuntimeInformation.OSArchitecture is Architecture.Arm64 ? "win-arm64" : "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return "osx-arm64";
        }

        return RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "linux-arm64",
            Architecture.Arm => "linux-arm",
            _ => "linux-x64",
        };
    }

    public static void CleanupOldWindowsExecutable()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return;
            }

            var oldPath = exePath + ".old";
            if (File.Exists(oldPath))
            {
                File.Delete(oldPath);
            }
        }
        catch
        {
        }
    }

    public static async Task<ReleaseManifest?> LoadInstalledManifestAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var path = Path.Combine(workingDirectory, ReleaseManifestFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync(stream, CliJsonContext.Default.ReleaseManifest, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> GetAvailableUpdateNoticeAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        if (string.Equals(Environment.GetEnvironmentVariable("SOLACE_NO_UPDATE_CHECK"), "1", StringComparison.Ordinal))
        {
            return null;
        }

        var installed = await LoadInstalledManifestAsync(workingDirectory, cancellationToken);
        if (installed is null || string.IsNullOrWhiteSpace(installed.Version) || string.Equals(installed.Version, "dev", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var channel = string.Equals(installed.Channel, "prerelease", StringComparison.OrdinalIgnoreCase)
            ? "prerelease"
            : "stable";

        var cachePath = GetUpdateCachePath(workingDirectory);
        UpdateCheckCache? cache = null;

        if (File.Exists(cachePath))
        {
            try
            {
                await using var stream = File.OpenRead(cachePath);
                cache = await JsonSerializer.DeserializeAsync(stream, CliJsonContext.Default.UpdateCheckCache, cancellationToken);
            }
            catch
            {
            }
        }

        var needsRefresh = cache is null ||
            !string.Equals(cache.Channel, channel, StringComparison.OrdinalIgnoreCase) ||
            (DateTimeOffset.UtcNow - cache.LastCheckedUtc) >= CheckInterval;

        if (needsRefresh)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(2.5));

                var latest = await FetchTargetReleaseAsync(
                    includePrerelease: string.Equals(channel, "prerelease", StringComparison.OrdinalIgnoreCase),
                    specificTag: null,
                    cts.Token);

                cache = new UpdateCheckCache(
                    DateTimeOffset.UtcNow,
                    latest?.TagName,
                    latest?.HtmlUrl,
                    channel);

                var cacheDir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(cacheDir))
                {
                    Directory.CreateDirectory(cacheDir);
                }

                var json = JsonSerializer.Serialize(cache, CliJsonContext.Default.UpdateCheckCache);
                await File.WriteAllTextAsync(cachePath, json, new UTF8Encoding(false), cancellationToken);
            }
            catch
            {
                try
                {
                    var backoffCache = new UpdateCheckCache(
                        DateTimeOffset.UtcNow.AddHours(-23),
                        cache?.LatestTag,
                        cache?.ReleaseUrl,
                        channel);

                    var cacheDir = Path.GetDirectoryName(cachePath);
                    if (!string.IsNullOrEmpty(cacheDir))
                    {
                        Directory.CreateDirectory(cacheDir);
                    }

                    var json = JsonSerializer.Serialize(backoffCache, CliJsonContext.Default.UpdateCheckCache);
                    await File.WriteAllTextAsync(cachePath, json, new UTF8Encoding(false), cancellationToken);
                }
                catch
                {
                }

                return null;
            }
        }

        if (cache?.LatestTag is not null && IsNewerVersion(cache.LatestTag, installed.Version))
        {
            return cache.LatestTag;
        }

        return null;
    }

    public static string GetExpectedAssetName(string tagName)
    {
        var rid = GetCurrentRid();
        var extension = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase) ? "zip" : "tar.gz";
        return $"solace-{tagName}-{rid}.{extension}";
    }

    public static bool HasMatchingPlatformAsset(GitHubRelease release)
    {
        var expectedAssetName = GetExpectedAssetName(release.TagName);
        return release.Assets.Any(a => string.Equals(a.Name, expectedAssetName, StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsNewerVersion(string candidateTag, string installedVersion)
    {
        if (!SemVer.TryParse(candidateTag, out var candidateVer) || !candidateVer.IsCliCompatible)
        {
            return false;
        }

        if (SemVer.TryParse(installedVersion, out var installedVer))
        {
            return candidateVer.CompareTo(installedVer) > 0;
        }

        return !string.Equals(candidateTag, installedVersion, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<GitHubRelease?> FetchTargetReleaseAsync(bool includePrerelease, string? specificTag, CancellationToken cancellationToken = default)
    {
        using var http = CreateGitHubHttpClient();

        if (!string.IsNullOrWhiteSpace(specificTag))
        {
            var url = $"https://api.github.com/repos/{GitHubRepo}/releases/tags/{Uri.EscapeDataString(specificTag)}";
            using var res = await http.GetAsync(url, cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
            return await JsonSerializer.DeserializeAsync(stream, CliJsonContext.Default.GitHubRelease, cancellationToken);
        }

        var listUrl = $"https://api.github.com/repos/{GitHubRepo}/releases?per_page=30";
        using var listRes = await http.GetAsync(listUrl, cancellationToken);
        if (!listRes.IsSuccessStatusCode)
        {
            return null;
        }

        await using var listStream = await listRes.Content.ReadAsStreamAsync(cancellationToken);
        var releases = await JsonSerializer.DeserializeAsync(listStream, CliJsonContext.Default.ListGitHubRelease, cancellationToken);
        if (releases is null)
        {
            return null;
        }

        GitHubRelease? bestRelease = null;
        SemVer bestVersion = default;

        foreach (var release in releases)
        {
            if (release.Draft || (release.Prerelease && !includePrerelease))
            {
                continue;
            }

            if (!SemVer.TryParse(release.TagName, out var version) || !version.IsCliCompatible)
            {
                continue;
            }

            if (!HasMatchingPlatformAsset(release))
            {
                continue;
            }

            if (bestRelease is null || version.CompareTo(bestVersion) > 0)
            {
                bestRelease = release;
                bestVersion = version;
            }
        }

        return bestRelease;
    }

    public static async Task<bool> DownloadAndApplyReleaseAsync(string workingDirectory, GitHubRelease release, ReleaseManifest? installedManifest, CancellationToken cancellationToken = default)
    {
        var rid = GetCurrentRid();
        var extension = rid.StartsWith("win-", StringComparison.OrdinalIgnoreCase) ? "zip" : "tar.gz";
        var expectedAssetName = GetExpectedAssetName(release.TagName);

        var asset = release.Assets.FirstOrDefault(a => string.Equals(a.Name, expectedAssetName, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Release [yellow]{Markup.Escape(release.TagName)}[/] does not contain an asset named [cyan]{Markup.Escape(expectedAssetName)}[/].");
            return false;
        }

        var checksumsAsset = release.Assets.FirstOrDefault(asset => string.Equals(asset.Name, "checksums.txt", StringComparison.OrdinalIgnoreCase));

        var tempDir = Path.Combine(Path.GetTempPath(), $"solace-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var archivePath = Path.Combine(tempDir, asset.Name);
            using var http = CreateGitHubHttpClient();

            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync($"Downloading [cyan]{Markup.Escape(asset.Name)}[/]...", async ctx =>
                {
                    await DownloadFileAsync(http, asset.BrowserDownloadUrl, archivePath, cancellationToken);

                    if (checksumsAsset is not null)
                    {
                        ctx.Status("Verifying SHA-256 checksum...");
                        var checksumsText = await http.GetStringAsync(checksumsAsset.BrowserDownloadUrl, cancellationToken);
                        VerifyChecksum(archivePath, asset.Name, checksumsText);
                    }
                });

            var extractDir = Path.Combine(tempDir, "extracted");
            Directory.CreateDirectory(extractDir);

            await AnsiConsole.Status()
                .Spinner(Spinner.Known.Dots)
                .StartAsync("Extracting release archive...", async _ =>
                {
                    if (extension is "zip")
                    {
                        ZipFile.ExtractToDirectory(archivePath, extractDir, overwriteFiles: true);
                    }
                    else
                    {
                        await ExtractTarGzAsync(archivePath, extractDir, cancellationToken);
                    }
                });

            // load new release manifest
            var newManifestPath = Path.Combine(extractDir, ReleaseManifestFileName);
            ReleaseManifest? newManifest = null;
            if (File.Exists(newManifestPath))
            {
                await using var ms = File.OpenRead(newManifestPath);
                newManifest = await JsonSerializer.DeserializeAsync(ms, CliJsonContext.Default.ReleaseManifest, cancellationToken);
            }

            // update docker-compose.yaml
            var stagedCompose = Path.Combine(extractDir, DockerComposeService.MainComposeFile);
            if (File.Exists(stagedCompose))
            {
                File.Copy(stagedCompose, Path.Combine(workingDirectory, DockerComposeService.MainComposeFile), overwrite: true);
            }

            // merge staticdata/
            var stagedStaticData = Path.Combine(extractDir, "staticdata");
            if (Directory.Exists(stagedStaticData) && newManifest is not null)
            {
                var mergeResult = StaticDataMerger.Merge(
                    stagedStaticData,
                    Path.Combine(workingDirectory, "staticdata"),
                    installedManifest,
                    newManifest);

                AnsiConsole.MarkupLine(
                    $"[green]Synced staticdata:[/] {mergeResult.Copied} updated, {mergeResult.Deleted} obsolete removed, {mergeResult.Preserved} user files preserved.");
            }

            // update migrator binary
            var migratorExeName = OperatingSystem.IsWindows() ? "solace-migrator.exe" : "solace-migrator";
            var stagedMigrator = Path.Combine(extractDir, "migrator", migratorExeName);
            if (File.Exists(stagedMigrator))
            {
                var targetMigratorDir = Path.Combine(workingDirectory, "migrator");
                Directory.CreateDirectory(targetMigratorDir);
                var targetMigrator = Path.Combine(targetMigratorDir, migratorExeName);
                ReplaceExecutable(stagedMigrator, targetMigrator, isCurrentProcess: false);
            }

            // self-update solace binary
            var cliExeName = OperatingSystem.IsWindows() ? "solace.exe" : "solace";
            var stagedCli = Path.Combine(extractDir, cliExeName);
            if (File.Exists(stagedCli))
            {
                var targetCli = Environment.ProcessPath ?? Path.Combine(workingDirectory, cliExeName);
                ReplaceExecutable(stagedCli, targetCli, isCurrentProcess: true);
            }

            // write new release.json last
            if (File.Exists(newManifestPath))
            {
                File.Copy(newManifestPath, Path.Combine(workingDirectory, ReleaseManifestFileName), overwrite: true);
            }

            // Refresh update-check cache so the installed release doesn't show a stale banner
            try
            {
                var updatedChannel = newManifest?.Channel ?? (release.Prerelease ? "prerelease" : "stable");
                var cachePath = GetUpdateCachePath(workingDirectory);
                var cacheDir = Path.GetDirectoryName(cachePath);
                if (!string.IsNullOrEmpty(cacheDir))
                {
                    Directory.CreateDirectory(cacheDir);
                }

                var freshCache = new UpdateCheckCache(DateTimeOffset.UtcNow, release.TagName, release.HtmlUrl, updatedChannel);
                var cacheJson = JsonSerializer.Serialize(freshCache, CliJsonContext.Default.UpdateCheckCache);
                await File.WriteAllTextAsync(cachePath, cacheJson, new UTF8Encoding(false), cancellationToken);
            }
            catch
            {
            }

            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            AnsiConsole.MarkupLine($"[bold red]Update failed:[/] {Markup.Escape(exception.Message)}");
            return false;
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static void ReplaceExecutable(string stagedFile, string targetFile, bool isCurrentProcess)
    {
        var targetDir = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrEmpty(targetDir))
        {
            Directory.CreateDirectory(targetDir);
        }

        var sameFsTemp = targetFile + ".new";
        File.Copy(stagedFile, sameFsTemp, overwrite: true);

        if (!OperatingSystem.IsWindows())
        {
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                       UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                       UnixFileMode.OtherRead | UnixFileMode.OtherExecute;
            File.SetUnixFileMode(sameFsTemp, mode);
            File.Move(sameFsTemp, targetFile, overwrite: true);
            return;
        }

        if (isCurrentProcess && File.Exists(targetFile))
        {
            var oldPath = targetFile + ".old";
            if (File.Exists(oldPath))
            {
                try
                {
                    File.Delete(oldPath);
                }
                catch
                {
                }
            }

            File.Move(targetFile, oldPath, overwrite: true);
        }

        File.Move(sameFsTemp, targetFile, overwrite: true);
    }

    private static async Task DownloadFileAsync(HttpClient http, string url, string destinationPath, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = File.Create(destinationPath);
        await input.CopyToAsync(output, cancellationToken);
    }

    private static void VerifyChecksum(string filePath, string assetName, string checksumsText)
    {
        string? expectedHash = null;
        foreach (var rawLine in checksumsText.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = rawLine.Trim().Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                var fileName = parts[^1].TrimStart('*');
                if (string.Equals(fileName, assetName, StringComparison.OrdinalIgnoreCase))
                {
                    expectedHash = parts[0].Trim();
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(expectedHash))
        {
            throw new InvalidOperationException($"Checksum entry for '{assetName}' was not found in checksums.txt.");
        }

        using var stream = File.OpenRead(filePath);
        var actualHash = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SHA-256 mismatch for {assetName}: expected {expectedHash}, got {actualHash}.");
        }
    }

    private static async Task ExtractTarGzAsync(string archivePath, string destinationDir, CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        await using var gzipStream = new GZipStream(fileStream, CompressionMode.Decompress);
        await TarFile.ExtractToDirectoryAsync(gzipStream, destinationDir, overwriteFiles: true, cancellationToken);
    }

    private static HttpClient CreateGitHubHttpClient()
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Solace-Cli", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static string GetUpdateCachePath(string workingDirectory)
    {
        var dataDir = Path.Combine(workingDirectory, "data");
        return Directory.Exists(dataDir)
            ? Path.Combine(dataDir, ".solace-update-check.json")
            : Path.Combine(workingDirectory, ".solace-update-check.json");
    }
}
