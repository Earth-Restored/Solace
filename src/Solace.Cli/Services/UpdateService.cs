using System.Buffers;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Solace.Cli.Commands;
using Solace.Cli.Models;
using Spectre.Console;

namespace Solace.Cli.Services;

internal static partial class UpdateService
{
    internal const string GitHubRepo = "Earth-Restored/Solace";
    private const string ReleaseManifestFileName = "release.json";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    public static string? UpdatedCliPath { get; private set; }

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

    public static async Task<AvailableUpdateNotice?> GetAvailableUpdateNoticeAsync(string workingDirectory, CancellationToken cancellationToken = default)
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
            !string.Equals(cache.InstalledVersion, installed.Version, StringComparison.OrdinalIgnoreCase) ||
            (TimeProvider.System.GetUtcNow() - cache.LastCheckedUtc) >= CheckInterval;

        if (needsRefresh)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromSeconds(2.5));

                var resolution = await FetchTargetReleaseWithRangeAsync(
                    includePrerelease: string.Equals(channel, "prerelease", StringComparison.OrdinalIgnoreCase),
                    specificTag: null,
                    installedVersion: installed.Version,
                    cts.Token);

                var notices = resolution is not null
                    ? ReleaseNotesParser.CollectForReleases(resolution.ReleasesInRange)
                    : [];

                cache = new UpdateCheckCache(
                    TimeProvider.System.GetUtcNow(),
                    resolution?.TargetRelease.TagName,
                    resolution?.TargetRelease.HtmlUrl,
                    channel,
                    HasBreakingChanges: notices.Any(notice => notice.Notices.HasBreakingChanges),
                    HasUpgradeNotes: notices.Any(notice => notice.Notices.HasUpgradeNotes),
                    InstalledVersion: installed.Version);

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
                        TimeProvider.System.GetUtcNow().AddHours(-23),
                        cache?.LatestTag,
                        cache?.ReleaseUrl,
                        channel,
                        cache?.HasBreakingChanges ?? false,
                        cache?.HasUpgradeNotes ?? false,
                        installed.Version);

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
            return new AvailableUpdateNotice(cache.LatestTag, cache.HasBreakingChanges, cache.HasUpgradeNotes);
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
        => (await FetchTargetReleaseWithRangeAsync(includePrerelease, specificTag, installedVersion: null, cancellationToken))?.TargetRelease;

    public static async Task<ReleaseResolution?> FetchTargetReleaseWithRangeAsync(
        bool includePrerelease,
        string? specificTag,
        string? installedVersion,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var http = CreateGitHubHttpClient();
            return await FetchTargetReleaseWithRangeCoreAsync(http, includePrerelease, specificTag, installedVersion, cancellationToken);
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
        {
            using var ipv4Http = CreateGitHubHttpClient(forceIPv4: true);
            return await FetchTargetReleaseWithRangeCoreAsync(ipv4Http, includePrerelease, specificTag, installedVersion, cancellationToken);
        }
    }

    private static async Task<ReleaseResolution?> FetchTargetReleaseWithRangeCoreAsync(HttpClient http, bool includePrerelease, string? specificTag, string? installedVersion, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(specificTag))
        {
            var url = $"https://api.github.com/repos/{GitHubRepo}/releases/tags/{Uri.EscapeDataString(specificTag)}";
            using var res = await http.GetAsync(url, cancellationToken);
            if (!res.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
            var target = await JsonSerializer.DeserializeAsync(stream, CliJsonContext.Default.GitHubRelease, cancellationToken);
            if (target is null)
            {
                return null;
            }

            IReadOnlyList<GitHubRelease> inRange = [target];
            if (SemVer.TryParse(installedVersion, out var installedVer) &&
                SemVer.TryParse(target.TagName, out var targetVer) &&
                targetVer > installedVer)
            {
                try
                {
                    var allReleases = await FetchReleaseListAsync(http, cancellationToken);
                    if (allReleases is not null)
                    {
                        inRange = SelectReleasesInRange(allReleases, installedVersion, target, includePrerelease || target.Prerelease);
                    }
                }
                catch (Exception) when (!cancellationToken.IsCancellationRequested)
                {
                }
            }

            return new ReleaseResolution(target, inRange);
        }

        var releases = await FetchReleaseListAsync(http, cancellationToken);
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

        if (bestRelease is null)
        {
            return null;
        }

        var releasesInRange = SelectReleasesInRange(releases, installedVersion, bestRelease, includePrerelease);
        return new ReleaseResolution(bestRelease, releasesInRange);
    }

    private static async Task<List<GitHubRelease>?> FetchReleaseListAsync(HttpClient http, CancellationToken cancellationToken)
    {
        var listUrl = $"https://api.github.com/repos/{GitHubRepo}/releases?per_page=30";
        using var listRes = await http.GetAsync(listUrl, cancellationToken);
        if (!listRes.IsSuccessStatusCode)
        {
            return null;
        }

        await using var listStream = await listRes.Content.ReadAsStreamAsync(cancellationToken);
        return await JsonSerializer.DeserializeAsync(listStream, CliJsonContext.Default.ListGitHubRelease, cancellationToken);
    }

    internal static List<GitHubRelease> SelectReleasesInRange(IReadOnlyList<GitHubRelease> allReleases, string? installedVersion, GitHubRelease targetRelease, bool includePrerelease)
    {
        if (!SemVer.TryParse(installedVersion, out var installedVer) ||
            !SemVer.TryParse(targetRelease.TagName, out var targetVer) ||
            targetVer <= installedVer)
        {
            return [targetRelease];
        }

        var byTag = new Dictionary<string, (GitHubRelease Release, SemVer Version)>(StringComparer.OrdinalIgnoreCase);

        foreach (var release in allReleases)
        {
            if (release.Draft)
            {
                continue;
            }

            var isTarget = string.Equals(release.TagName, targetRelease.TagName, StringComparison.OrdinalIgnoreCase);
            if (release.Prerelease && !includePrerelease && !isTarget)
            {
                continue;
            }

            if (!SemVer.TryParse(release.TagName, out var version) || !version.IsCliCompatible)
            {
                continue;
            }

            if (version > installedVer && version <= targetVer)
            {
                byTag[release.TagName] = (release, version);
            }
        }

        if (!byTag.ContainsKey(targetRelease.TagName))
        {
            byTag[targetRelease.TagName] = (targetRelease, targetVer);
        }

        return [.. byTag.Values
            .OrderBy(entry => entry.Version)
            .Select(entry => entry.Release)];
    }

    public static async Task<bool> DownloadAndApplyReleaseAsync(string workingDirectory, GitHubRelease release, ReleaseManifest? installedManifest, CancellationToken cancellationToken = default)
    {
        UpdatedCliPath = null;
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
            var http = CreateGitHubHttpClient();
            var usingIPv4 = false;

            try
            {
                await ConsoleProgress.CreateDownloadProgress()
                    .StartAsync(async ctx =>
                    {
                        var downloadTask = ctx.AddTask($"Downloading [cyan]{Markup.Escape(asset.Name)}[/]");
                        if (asset.Size > 0)
                        {
                            downloadTask.MaxValue = asset.Size;
                        }
                        else
                        {
                            downloadTask.IsIndeterminate = true;
                        }

                        try
                        {
                            await DownloadFileAsync(http, asset.BrowserDownloadUrl, archivePath, asset.Size, downloadTask, cancellationToken);
                        }
                        catch (Exception exception) when (exception is HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
                        {
                            http.Dispose();
                            http = CreateGitHubHttpClient(forceIPv4: true);
                            usingIPv4 = true;

                            downloadTask.Value = 0;
                            downloadTask.Description = $"Retrying [cyan]{Markup.Escape(asset.Name)}[/] over IPv4";
                            await DownloadFileAsync(http, asset.BrowserDownloadUrl, archivePath, asset.Size, downloadTask, cancellationToken);
                        }

                        downloadTask.IsIndeterminate = false;
                        downloadTask.Value = downloadTask.MaxValue;
                        downloadTask.Description = $"[green]Downloaded[/] [cyan]{Markup.Escape(asset.Name)}[/]";
                        downloadTask.StopTask();

                        if (checksumsAsset is not null)
                        {
                            var verifyTask = ctx.AddTask("Verifying SHA-256 checksum");
                            verifyTask.IsIndeterminate = true;

                            string checksumsText;
                            try
                            {
                                checksumsText = await http.GetStringAsync(checksumsAsset.BrowserDownloadUrl, cancellationToken);
                            }
                            catch (Exception exception) when (!usingIPv4 && exception is HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
                            {
                                http.Dispose();
                                http = CreateGitHubHttpClient(forceIPv4: true);
                                usingIPv4 = true;
                                checksumsText = await http.GetStringAsync(checksumsAsset.BrowserDownloadUrl, cancellationToken);
                            }

                            await VerifyChecksumAsync(archivePath, asset.Name, checksumsText, verifyTask, cancellationToken);

                            verifyTask.IsIndeterminate = false;
                            verifyTask.Value = verifyTask.MaxValue;
                            verifyTask.Description = "[green]Verified SHA-256 checksum[/]";
                            verifyTask.StopTask();
                        }
                    });
            }
            finally
            {
                http.Dispose();
            }

            var extractDir = Path.Combine(tempDir, "extracted");
            Directory.CreateDirectory(extractDir);

            ReleaseManifest? newManifest = null;
            var newManifestPath = Path.Combine(extractDir, ReleaseManifestFileName);

            await ConsoleProgress.CreateTaskProgress()
                .StartAsync(async ctx =>
                {
                    var extractTask = ctx.AddTask("Extracting release archive");
                    if (extension is "zip")
                    {
                        ExtractZipWithProgress(archivePath, extractDir, extractTask, cancellationToken);
                    }
                    else
                    {
                        await ExtractTarGzAsync(archivePath, extractDir, extractTask, cancellationToken);
                    }

                    extractTask.IsIndeterminate = false;
                    extractTask.Value = extractTask.MaxValue;
                    extractTask.Description = "[green]Extracted release archive[/]";
                    extractTask.StopTask();

                    // load new release manifest
                    if (File.Exists(newManifestPath))
                    {
                        await using var ms = File.OpenRead(newManifestPath);
                        newManifest = await JsonSerializer.DeserializeAsync(ms, CliJsonContext.Default.ReleaseManifest, cancellationToken);
                    }

                });

            // update docker-compose.yaml
            var stagedCompose = Path.Combine(extractDir, DockerComposeService.MainComposeFile);
            if (File.Exists(stagedCompose))
            {
                File.Copy(stagedCompose, Path.Combine(workingDirectory, DockerComposeService.MainComposeFile), overwrite: true);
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

            // self-update solace binary before syncing staticdata so the new CLI handles the sync
            var cliExeName = OperatingSystem.IsWindows() ? "solace.exe" : "solace";
            var stagedCli = Path.Combine(extractDir, cliExeName);
            if (File.Exists(stagedCli))
            {
                var targetCli = Environment.ProcessPath ?? Path.Combine(workingDirectory, cliExeName);
                ReplaceExecutable(stagedCli, targetCli, isCurrentProcess: true);
                UpdatedCliPath = targetCli;
            }

            // merge staticdata/ using the newly installed CLI binary (if supported)
            var stagedStaticData = Path.Combine(extractDir, "staticdata");
            if (Directory.Exists(stagedStaticData) && newManifest is not null)
            {
                var synced = await SyncStaticDataAsync(UpdatedCliPath, stagedStaticData, workingDirectory, newManifestPath, installedManifest, newManifest, cancellationToken);

                if (!synced)
                {
                    return false;
                }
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

                var freshCache = new UpdateCheckCache(TimeProvider.System.GetUtcNow(), release.TagName, release.HtmlUrl, updatedChannel);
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

    internal static async Task<bool> SyncStaticDataAsync(string? cliExecutablePath, string stagedStaticDataDir, string workingDirectory, string newManifestPath, ReleaseManifest? installedManifest, ReleaseManifest newManifest, CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(cliExecutablePath) &&
            File.Exists(cliExecutablePath) &&
            await SupportsStaticDataSyncAsync(cliExecutablePath, cancellationToken))
        {
            var startInfo = new ProcessStartInfo(cliExecutablePath,
            [
                SyncStaticDataCommand.CommandName,
                SyncStaticDataCommand.SourceOptionName, stagedStaticDataDir,
                SyncStaticDataCommand.WorkingDirOptionName, workingDirectory,
                SyncStaticDataCommand.NewManifestOptionName, newManifestPath
            ])
            {
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
            };

            var exitStatus = await Process.RunAsync(startInfo, cancellationToken);
            if (exitStatus.ExitCode is not 0)
            {
                AnsiConsole.MarkupLine($"[bold red]Static data sync failed with exit code {exitStatus.ExitCode}.[/]");
                return false;
            }

            return true;
        }

        await SyncStaticDataCommand.SyncWithProgressAsync(stagedStaticDataDir, workingDirectory, installedManifest, newManifest);
        return true;
    }

    internal static async Task<bool> SupportsStaticDataSyncAsync(string cliExecutablePath, CancellationToken cancellationToken = default)
    {
        try
        {
            var startInfo = new ProcessStartInfo(cliExecutablePath,
            [
                SyncStaticDataCommand.CommandName,
                "--help"
            ])
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            var output = await Process.RunAndCaptureTextAsync(startInfo, cancellationToken);

            return output.ExitStatus.ExitCode is 0 &&
                (output.StandardOutput.Contains(SyncStaticDataCommand.NewManifestOptionName, StringComparison.Ordinal) ||
                (string.IsNullOrWhiteSpace(output.StandardOutput) && string.IsNullOrWhiteSpace(output.StandardError)));
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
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

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destinationPath,
        long expectedSize,
        ProgressTask progressTask,
        CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        var totalBytes = response.Content.Headers.ContentLength ?? (expectedSize > 0 ? expectedSize : null);
        var hasKnownLength = totalBytes is > 0;
        if (hasKnownLength)
        {
            progressTask.MaxValue = totalBytes!.Value;
            progressTask.IsIndeterminate = false;
        }
        else
        {
            progressTask.IsIndeterminate = true;
        }

        await using var input = await response.Content.ReadAsStreamAsync(cancellationToken);
        await using var output = File.Create(destinationPath);

        long totalBytesRead = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int bytesRead;
            while ((bytesRead = await input.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await output.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                totalBytesRead += bytesRead;

                if (hasKnownLength)
                {
                    if (totalBytesRead > progressTask.MaxValue)
                    {
                        progressTask.MaxValue = totalBytesRead;
                    }

                    progressTask.Increment(bytesRead);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (!hasKnownLength)
        {
            progressTask.MaxValue = long.Max(1, totalBytesRead);
            progressTask.Value = progressTask.MaxValue;
        }
    }

    private static async Task VerifyChecksumAsync(
        string filePath,
        string assetName,
        string checksumsText,
        ProgressTask progressTask,
        CancellationToken cancellationToken)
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

        await using var stream = File.OpenRead(filePath);
        if (stream.Length > 0)
        {
            progressTask.MaxValue = stream.Length;
            progressTask.IsIndeterminate = false;
        }

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(81920);
        try
        {
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                hasher.AppendData(buffer, 0, bytesRead);
                progressTask.Increment(bytesRead);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        var actualHash = Convert.ToHexStringLower(hasher.GetHashAndReset());
        if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"SHA-256 mismatch for {assetName}: expected {expectedHash}, got {actualHash}.");
        }
    }

    private static void ExtractZipWithProgress(
        string archivePath,
        string destinationDir,
        ProgressTask progressTask,
        CancellationToken cancellationToken)
    {
        var extractRootWithoutSeparator = Path.GetFullPath(destinationDir)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var extractRoot = extractRootWithoutSeparator + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using var archive = ZipFile.OpenRead(archivePath);
        var totalBytes = archive.Entries.Sum(entry => entry.Length);
        var useBytes = totalBytes > 0;
        progressTask.MaxValue = useBytes ? totalBytes : int.Max(1, archive.Entries.Count);

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isDirectory = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            var destinationPath = Path.GetFullPath(Path.Combine(extractRoot, entry.FullName));
            var isRootDirectory = isDirectory && string.Equals(
                destinationPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                extractRootWithoutSeparator,
                comparison);

            if (!isRootDirectory && !destinationPath.StartsWith(extractRoot, comparison))
            {
                throw new IOException($"Archive entry '{entry.FullName}' resolves outside target directory.");
            }

            if (isDirectory)
            {
                Directory.CreateDirectory(destinationPath);
            }
            else
            {
                var parentDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    Directory.CreateDirectory(parentDir);
                }

                entry.ExtractToFile(destinationPath, overwrite: true);
            }

            progressTask.Increment(useBytes ? entry.Length : 1);
        }
    }

    private static async Task ExtractTarGzAsync(
        string archivePath,
        string destinationDir,
        ProgressTask progressTask,
        CancellationToken cancellationToken)
    {
        await using var fileStream = File.OpenRead(archivePath);
        if (fileStream.Length > 0)
        {
            progressTask.MaxValue = fileStream.Length;
        }
        else
        {
            progressTask.IsIndeterminate = true;
        }

        using var progressStream = new ProgressReadStream(fileStream, bytes => progressTask.Increment(bytes));
        await using var gzipStream = new GZipStream(progressStream, CompressionMode.Decompress);
        await TarFile.ExtractToDirectoryAsync(gzipStream, destinationDir, overwriteFiles: true, cancellationToken);
    }

    private static HttpClient CreateGitHubHttpClient(bool forceIPv4 = false)
    {
        HttpClient client;
        if (forceIPv4)
        {
            var handler = new SocketsHttpHandler
            {
                ConnectCallback = ConnectIPv4Async,
            };
            client = new HttpClient(handler, disposeHandler: true);
        }
        else
        {
            client = new HttpClient();
        }

        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Solace-Cli", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    private static async ValueTask<Stream> ConnectIPv4Async(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var addresses = await Dns.GetHostAddressesAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, cancellationToken);
        if (addresses.Length is 0)
        {
            throw new HttpRequestException($"No IPv4 addresses found for {context.DnsEndPoint.Host}.");
        }

        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static async Task<int> RelaunchInteractiveCliAsync(string executablePath)
    {
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[cyan]Reloading updated Solace CLI...[/]");
        await Console.Out.FlushAsync();
        await Console.Error.FlushAsync();

        if (!OperatingSystem.IsWindows())
        {
            TryExecUnix(executablePath);
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = Environment.CurrentDirectory,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo);
        if (process is null)
        {
            AnsiConsole.MarkupLine("[bold yellow]Warning:[/] Could not automatically reload the updated CLI. Please exit and reopen Solace.");
            return 1;
        }

        ConsoleCancelEventHandler cancelHandler = (_, args) => args.Cancel = true;
        Console.CancelKeyPress += cancelHandler;
        try
        {
            await process.WaitForExitAsync();
            return process.ExitCode;
        }
        finally
        {
            Console.CancelKeyPress -= cancelHandler;
        }
    }

    private static void TryExecUnix(string executablePath)
    {
        var arg0 = Marshal.StringToCoTaskMemUTF8(executablePath);
        try
        {
            nint[] argv = [arg0, 0];
            _ = Execv(executablePath, argv);
        }
        catch
        {
        }
        finally
        {
            Marshal.FreeCoTaskMem(arg0);
        }
    }

    [LibraryImport("libc", EntryPoint = "execv", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Execv(string path, nint[] argv);

    private static string GetUpdateCachePath(string workingDirectory)
    {
        var dataDir = Path.Combine(workingDirectory, "data");
        return Directory.Exists(dataDir)
            ? Path.Combine(dataDir, ".solace-update-check.json")
            : Path.Combine(workingDirectory, ".solace-update-check.json");
    }
}
