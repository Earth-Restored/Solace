using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace Solace.Mobile.Android.Services;

public static partial class AndroidUpdateService
{
    private const string GitHubRepo = "Earth-Restored/Solace";
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);
    private static readonly string[] X64AbiTokens = ["x86_64", "x64"];
    private static readonly string[] Arm64AbiTokens = ["arm64-v8a", "arm64", "aarch64"];
    private static readonly HttpClient Http = CreateHttpClient();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static string GetInstalledVersion(Context context)
    {
        try
        {
            var info = context.PackageManager?.GetPackageInfo(context.PackageName!, PackageInfoFlags.MatchDefaultOnly);
            if (!string.IsNullOrWhiteSpace(info?.VersionName))
            {
                return info.VersionName;
            }
        }
        catch
        {
            // Fallback below
        }

        return "0.0.0";
    }

    public static string GetDeviceAbi()
        => Build.SupportedAbis?.FirstOrDefault() ?? "arm64-v8a";

    public static async Task<AvailableUpdateInfo?> CheckForUpdateAsync(
        Context context,
        string filesDir,
        UpdateChannel channel,
        bool forceRefresh,
        CancellationToken cancellationToken)
    {
        var cachePath = Path.Combine(filesDir, "update-cache.json");
        UpdateCheckCache? cache = null;

        if (!forceRefresh && File.Exists(cachePath))
        {
            try
            {
                cache = JsonSerializer.Deserialize<UpdateCheckCache>(await File.ReadAllTextAsync(cachePath, cancellationToken), JsonOptions);
            }
            catch
            {
                cache = null;
            }
        }

        var installedVersion = GetInstalledVersion(context);
        var needsRefresh = forceRefresh
            || cache is null
            || cache.Channel != channel
            || (DateTimeOffset.UtcNow - cache.LastCheckedUtc) >= CheckInterval;

        AvailableUpdateInfo? candidate;
        if (needsRefresh)
        {
            candidate = await FetchLatestReleaseAsync(channel, GetDeviceAbi(), cancellationToken);
            var newCache = new UpdateCheckCache(DateTimeOffset.UtcNow, channel, candidate);
            try
            {
                Directory.CreateDirectory(filesDir);
                await File.WriteAllTextAsync(cachePath, JsonSerializer.Serialize(newCache, JsonOptions), cancellationToken);
            }
            catch
            {
                // Best-effort cache write
            }
        }
        else
        {
            candidate = cache?.Latest;
        }

        if (candidate is null)
        {
            return null;
        }

        return IsNewerVersion(candidate.Version, installedVersion) ? candidate : null;
    }

    public static async Task<string> DownloadAndVerifyApkAsync(
        AvailableUpdateInfo update,
        string cacheDir,
        IProgress<UpdateDownloadProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(update.ChecksumDownloadUrl))
        {
            throw new InvalidOperationException("Release does not include a SHA-256 checksum file; refusing to install unverified APK.");
        }

        var updatesDir = Path.Combine(cacheDir, "updates");
        Directory.CreateDirectory(updatesDir);

        // Clean up any stale APK files from previous update attempts
        foreach (var stale in Directory.EnumerateFiles(updatesDir, "*.apk"))
        {
            try
            {
                File.Delete(stale);
            }
            catch
            {
            }
        }

        var targetApkPath = Path.Combine(updatesDir, Path.GetFileName(update.ApkAssetName));
        var tempPath = targetApkPath + ".part";

        try
        {
            progress?.Report(new UpdateDownloadProgress("Downloading checksum...", 0, update.ApkSizeBytes));
            var checksumText = await Http.GetStringAsync(update.ChecksumDownloadUrl, cancellationToken);
            var expectedHash = ParseSha256ForFile(checksumText, update.ApkAssetName)
                ?? throw new InvalidOperationException($"Checksum file '{update.ChecksumAssetName}' does not contain an entry for '{update.ApkAssetName}'.");

            progress?.Report(new UpdateDownloadProgress("Downloading APK...", 0, update.ApkSizeBytes));
            using var response = await Http.GetAsync(update.ApkDownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength ?? update.ApkSizeBytes;
            await using (var source = await response.Content.ReadAsStreamAsync(cancellationToken))
            await using (var destination = File.Create(tempPath))
            {
                var buffer = new byte[81920];
                long downloaded = 0;
                int bytesRead;
                while ((bytesRead = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    downloaded += bytesRead;
                    progress?.Report(new UpdateDownloadProgress("Downloading APK...", downloaded, totalBytes));
                }
            }

            progress?.Report(new UpdateDownloadProgress("Verifying SHA-256 checksum...", totalBytes ?? 0, totalBytes));
            string actualHash;
            await using (var verifyStream = File.OpenRead(tempPath))
            {
                var hashBytes = await SHA256.HashDataAsync(verifyStream, cancellationToken);
                actualHash = Convert.ToHexStringLower(hashBytes);
            }

            if (!string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"SHA-256 mismatch for '{update.ApkAssetName}'. Expected {expectedHash}, got {actualHash}.");
            }

            File.Move(tempPath, targetApkPath, overwrite: true);
            progress?.Report(new UpdateDownloadProgress("Verified. Ready to install.", totalBytes ?? 0, totalBytes));
            return targetApkPath;
        }
        catch
        {
            try
            {
                File.Delete(tempPath);
            }
            catch
            {
            }

            try
            {
                File.Delete(targetApkPath);
            }
            catch
            {
            }

            throw;
        }
    }

    public static bool IsNewerVersion(string candidateVersion, string installedVersion)
        => ComputeVersionCode(candidateVersion) > ComputeVersionCode(installedVersion);

    public static int ComputeVersionCode(string versionText)
    {
        if (string.IsNullOrWhiteSpace(versionText))
        {
            return 1;
        }

        var trimmed = versionText.Trim().TrimStart('v', 'V');
        var match = SemVerRegex().Match(trimmed);
        if (!match.Success)
        {
            return 1;
        }

        var major = int.Parse(match.Groups["major"].Value, CultureInfo.InvariantCulture);
        var minor = int.Parse(match.Groups["minor"].Value, CultureInfo.InvariantCulture);
        var patch = int.Parse(match.Groups["patch"].Value, CultureInfo.InvariantCulture);
        var pre = match.Groups["pre"].Value;

        var preOffset = 999;
        if (!string.IsNullOrEmpty(pre))
        {
            var preMatch = PreReleaseRegex().Match(pre);
            var label = preMatch.Success ? preMatch.Groups["label"].Value.ToLowerInvariant() : pre.ToLowerInvariant();
            var number = preMatch.Success && int.TryParse(preMatch.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                ? int.Clamp(parsed, 1, 199)
                : 1;

            preOffset = label switch
            {
                "alpha" => 100 + number,
                "beta" => 300 + number,
                "rc" => 500 + number,
                _ => int.Clamp(number, 1, 99),
            };
        }

        return (major * 10_000_000) + (minor * 100_000) + (patch * 1_000) + preOffset;
    }

    private static async Task<AvailableUpdateInfo?> FetchLatestReleaseAsync(
        UpdateChannel channel,
        string abi,
        CancellationToken cancellationToken)
    {
        var includePrerelease = channel == UpdateChannel.Prerelease;
        var url = includePrerelease
            ? $"https://api.github.com/repos/{GitHubRepo}/releases?per_page=15"
            : $"https://api.github.com/repos/{GitHubRepo}/releases/latest";

        using var response = await Http.GetAsync(url, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        var json = await response.Content.ReadAsStringAsync(cancellationToken);
        List<GitHubRelease> releases;
        if (includePrerelease)
        {
            releases = JsonSerializer.Deserialize<List<GitHubRelease>>(json, JsonOptions) ?? [];
        }
        else
        {
            var single = JsonSerializer.Deserialize<GitHubRelease>(json, JsonOptions);
            releases = single is null ? [] : [single];
        }

        foreach (var release in releases)
        {
            if (release.Draft || (!includePrerelease && release.Prerelease))
            {
                continue;
            }

            var version = release.TagName.TrimStart('v', 'V');
            // Ignore legacy 0.x.x releases (matching Solace.Cli)
            if (ComputeVersionCode(version) < 10_000_000)
            {
                continue;
            }

            var apkAsset = FindMatchingApkAsset(release.Assets, abi);
            if (apkAsset is null)
            {
                continue;
            }

            var checksumAsset = FindChecksumAsset(release.Assets, apkAsset.Name);

            return new AvailableUpdateInfo(
                release.TagName,
                version,
                apkAsset.Name,
                apkAsset.BrowserDownloadUrl,
                apkAsset.Size,
                checksumAsset?.Name,
                checksumAsset?.BrowserDownloadUrl,
                release.HtmlUrl);
        }

        return null;
    }

    private static GitHubAsset? FindMatchingApkAsset(List<GitHubAsset>? assets, string abi)
    {
        if (assets is null || assets.Count == 0)
        {
            return null;
        }

        var abiTokens = abi.Equals("x86_64", StringComparison.OrdinalIgnoreCase)
            ? X64AbiTokens
            : Arm64AbiTokens;

        return assets.FirstOrDefault(a =>
            a.Name.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)
            && abiTokens.Any(t => a.Name.Contains(t, StringComparison.OrdinalIgnoreCase)));
    }

    private static GitHubAsset? FindChecksumAsset(List<GitHubAsset>? assets, string apkName)
    {
        if (assets is null || assets.Count == 0)
        {
            return null;
        }

        return assets.FirstOrDefault(a => a.Name.Equals(apkName + ".sha256", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.Equals("checksums.txt", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
            ?? assets.FirstOrDefault(a => a.Name.Contains("sha256", StringComparison.OrdinalIgnoreCase));
    }

    private static string? ParseSha256ForFile(string checksumContent, string fileName)
    {
        var lines = checksumContent.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 1 && IsHexSha256(parts[0]) && lines.Length == 1)
            {
                return parts[0].ToLowerInvariant();
            }

            if (parts.Length >= 2 && IsHexSha256(parts[0]))
            {
                var entryName = parts[1].TrimStart('*');
                if (Path.GetFileName(entryName).Equals(fileName, StringComparison.OrdinalIgnoreCase))
                {
                    return parts[0].ToLowerInvariant();
                }
            }
        }

        return null;
    }

    private static bool IsHexSha256(string value)
        => value.Length == 64 && value.All(Uri.IsHexDigit);

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(10),
        };
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Solace-Android", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    [GeneratedRegex(@"^(?<major>\d+)\.(?<minor>\d+)\.(?<patch>\d+)(?:-(?<pre>[0-9A-Za-z.\-]+))?(?:\+.*)?$", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex SemVerRegex();

    [GeneratedRegex(@"^(?<label>[A-Za-z]+)[\.\-]?(?<num>\d+)?", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PreReleaseRegex();

    private sealed record UpdateCheckCache(
        DateTimeOffset LastCheckedUtc,
        UpdateChannel Channel,
        AvailableUpdateInfo? Latest);

    private sealed class GitHubRelease
    {
        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("html_url")]
        public string? HtmlUrl { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubAsset>? Assets { get; set; }
    }

    private sealed class GitHubAsset
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; } = string.Empty;
    }
}
