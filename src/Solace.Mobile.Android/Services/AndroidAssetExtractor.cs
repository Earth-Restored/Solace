using System.Formats.Tar;
using System.IO.Compression;
using Android.Content;
using Android.Content.Res;
using Android.OS;

namespace Solace.Mobile.Android.Services;

public static class AndroidAssetExtractor
{
    public static async Task EnsureAssetsExtractedAsync(
        Context context,
        string filesDir,
        Action<string> log,
        CancellationToken cancellationToken)
    {
        var assets = context.Assets ?? throw new InvalidOperationException("Android AssetManager is unavailable.");
        var stampPath = Path.Combine(filesDir, ".assets-version");
        var versionStamp = GetAppVersionStamp(context);

        if (File.Exists(stampPath) && File.ReadAllText(stampPath).Trim() == versionStamp)
        {
            log($"Assets up to date ({versionStamp}).");
            return;
        }

        var assetList = assets.List(string.Empty) ?? [];

        if (assetList.Contains("postgres-share.tar.gz"))
        {
            var pgShareDir = Path.Combine(filesDir, "postgres", "share");
            log("Extracting PostgreSQL share files...");
            await ExtractTarGzAssetAsync(assets, "postgres-share.tar.gz", pgShareDir, cleanFirst: true, cancellationToken);
        }

        var abi = Build.SupportedAbis?.FirstOrDefault() ?? "arm64-v8a";
        var pgLibAsset = $"postgres-lib-{abi}.tar.gz";
        if (assetList.Contains(pgLibAsset))
        {
            var pgLibDir = Path.Combine(filesDir, "postgres", "lib");
            log($"Extracting PostgreSQL loadable modules ({abi})...");
            await ExtractTarGzAssetAsync(assets, pgLibAsset, pgLibDir, cleanFirst: true, cancellationToken);
            foreach (var soFile in Directory.EnumerateFiles(pgLibDir, "*.so"))
            {
                try
                {
                    File.SetUnixFileMode(soFile, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
                }
                catch
                {
                }
            }
        }

        var jreAsset = $"jre21-{abi}.tar.gz";
        if (assetList.Contains(jreAsset))
        {
            var jreDir = JavaRuntimeManager.GetJavaHome(filesDir);
            log($"Extracting bundled JRE 21 ({abi})...");
            await ExtractTarGzAssetAsync(assets, jreAsset, jreDir, cleanFirst: true, cancellationToken);
            JavaRuntimeManager.SetNativeLibrariesReadOnly(jreDir);
        }

        if (assetList.Contains("staticdata.tar.gz"))
        {
            var staticDataDir = Path.Combine(filesDir, "staticdata");
            var preserveGenoa = ResourcePackImporter.IsGenoaPackImported(filesDir);
            log("Extracting staticdata (first launch only)...");
            await ExtractTarGzAssetAsync(
                assets,
                "staticdata.tar.gz",
                staticDataDir,
                cleanFirst: false,
                cancellationToken,
                skipPredicate: preserveGenoa
                    ? static relativeName => string.Equals(relativeName, ResourcePackImporter.GenoaPackRelativePath, StringComparison.Ordinal)
                    : null);
        }

        if (assetList.Contains("webportal-wwwroot.tar.gz"))
        {
            var webRoot = Path.Combine(filesDir, "webportal", "wwwroot");
            log("Extracting WebPortal static assets...");
            await ExtractTarGzAssetAsync(assets, "webportal-wwwroot.tar.gz", webRoot, cleanFirst: true, cancellationToken);
        }

        if (assetList.Contains("auth-wwwroot.tar.gz"))
        {
            var authRoot = Path.Combine(filesDir, "auth-wwwroot");
            log("Extracting AuthServer static assets...");
            await ExtractTarGzAssetAsync(assets, "auth-wwwroot.tar.gz", authRoot, cleanFirst: true, cancellationToken);
        }

        if (assetList.Contains("public_suffix_list.dat"))
        {
            var pslPath = Path.Combine(filesDir, "public_suffix_list.dat");
            await using var src = assets.Open("public_suffix_list.dat");
            await using var dst = File.Create(pslPath);
            await src.CopyToAsync(dst, cancellationToken);
        }

        if (assetList.Contains("Solace.WebPortal.staticwebassets.endpoints.json"))
        {
            var manifestPath = Path.Combine(filesDir, "Solace.WebPortal.staticwebassets.endpoints.json");
            await using var src = assets.Open("Solace.WebPortal.staticwebassets.endpoints.json");
            await using var dst = File.Create(manifestPath);
            await src.CopyToAsync(dst, cancellationToken);
        }

        await File.WriteAllTextAsync(stampPath, versionStamp, cancellationToken);
        log("Asset extraction complete.");
    }

    private static string GetAppVersionStamp(Context context)
    {
        try
        {
            var pm = context.PackageManager;
            var info = pm?.GetPackageInfo(context.PackageName!, global::Android.Content.PM.PackageInfoFlags.MatchDefaultOnly);
            if (info is not null)
            {
                return $"{info.LongVersionCode}-{info.LastUpdateTime}";
            }
        }
        catch
        {
            // fallback below
        }

        return "dev-1";
    }

    private static async Task ExtractTarGzAssetAsync(
        AssetManager assets,
        string assetName,
        string destinationDir,
        bool cleanFirst,
        CancellationToken cancellationToken,
        Func<string, bool>? skipPredicate = null)
    {
        if (cleanFirst && Directory.Exists(destinationDir))
        {
            Directory.Delete(destinationDir, recursive: true);
        }

        Directory.CreateDirectory(destinationDir);
        var fullDest = Path.GetFullPath(destinationDir);

        await using var rawStream = assets.Open(assetName);
        await using var gzipStream = new GZipStream(rawStream, CompressionMode.Decompress);
        await using var tarReader = new TarReader(gzipStream);

        while (await tarReader.GetNextEntryAsync(copyData: false, cancellationToken) is { } entry)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativeName = entry.Name.TrimStart('.', '/');
            if (string.IsNullOrEmpty(relativeName))
            {
                continue;
            }

            if (skipPredicate is not null && skipPredicate(relativeName))
            {
                continue;
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullDest, relativeName));
            if (!targetPath.StartsWith(fullDest, StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(targetPath);
                continue;
            }

            if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                var parent = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                await entry.ExtractToFileAsync(targetPath, overwrite: true, cancellationToken);
            }
        }
    }
}
