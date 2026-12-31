using Android;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Provider;
using Avalonia.Android;
using Solace.Mobile.Android.Services;
using AndroidNetUri = Android.Net.Uri;

namespace Solace.Mobile.Android;

[Activity(
    Label = "Solace Server",
    Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    MainLauncher = true,
    LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    private const int RequestNotificationPermissionCode = 2001;
    private const int RequestFilePickCode = 2002;
    private static readonly string[] BackupMimeTypes = ["application/zip", "application/octet-stream"];

    public static MainActivity? Current { get; private set; }

    private TaskCompletionSource<string?>? _filePickTcs;
    private string _filePickExtension = ".zip";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
        RequestNotificationPermissionIfNeeded();
#if DEBUG
        HandleSmokeTestIntent(Intent);
#endif
    }

#if DEBUG
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        HandleSmokeTestIntent(intent);
    }

    private void HandleSmokeTestIntent(Intent? intent)
    {
        var action = intent?.GetStringExtra("solace_smoke_action");
        if (string.Equals(action, "start", StringComparison.OrdinalIgnoreCase))
        {
            SolaceServerController.RequestStart(this);
        }
        else if (string.Equals(action, "stop", StringComparison.OrdinalIgnoreCase))
        {
            SolaceServerController.RequestStop(this);
        }
    }
#endif

    protected override void OnResume()
    {
        base.OnResume();
        Current = this;
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }

        base.OnDestroy();
    }

    public void RequestNotificationPermissionIfNeeded()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            return;
        }

        if (CheckSelfPermission(Manifest.Permission.PostNotifications) != Permission.Granted)
        {
            RequestPermissions([Manifest.Permission.PostNotifications], RequestNotificationPermissionCode);
        }
    }

    public bool IsBackgroundAllowed()
    {
        var notificationsGranted = !OperatingSystem.IsAndroidVersionAtLeast(33)
            || CheckSelfPermission(Manifest.Permission.PostNotifications) is Permission.Granted;

        var pm = GetSystemService(PowerService) as PowerManager;
        var batteryIgnored = pm?.IsIgnoringBatteryOptimizations(PackageName) is true;

        return notificationsGranted && batteryIgnored;
    }

    public void RequestBatteryOptimizationExemption()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.M)
        {
            return;
        }

        var powerManager = GetSystemService(PowerService) as PowerManager;
        if (powerManager?.IsIgnoringBatteryOptimizations(PackageName) is true)
        {
            return;
        }

        try
        {
            var intent = new Intent(Settings.ActionRequestIgnoreBatteryOptimizations);
            intent.SetData(AndroidNetUri.Parse($"package:{PackageName}"));
            StartActivity(intent);
        }
        catch
        {
            // Fallback to general battery optimization settings if direct prompt is restricted
            try
            {
                StartActivity(new Intent(Settings.ActionIgnoreBatteryOptimizationSettings));
            }
            catch
            {
                // ignore
            }
        }
    }

    public void OpenUrlInBrowser(string url)
    {
        try
        {
            var intent = new Intent(Intent.ActionView, AndroidNetUri.Parse(url));
            StartActivity(intent);
        }
        catch
        {
            // ignore
        }
    }

    public void CopyToClipboard(string label, string text)
    {
        var clipboard = GetSystemService(ClipboardService) as ClipboardManager;
        clipboard?.PrimaryClip = ClipData.NewPlainText(label, text);
    }

    public bool CanInstallPackages()
        => PackageManager?.CanRequestPackageInstalls() is true;

    public void RequestInstallPackagesPermission()
    {
        var intent = new Intent(Settings.ActionManageUnknownAppSources);
        intent.SetData(AndroidNetUri.Parse($"package:{PackageName}"));
        StartActivity(intent);
    }

    public void InstallApk(string apkPath)
    {
        var file = new Java.IO.File(apkPath);
        var authority = $"{PackageName}.fileprovider";
        var contentUri = AndroidX.Core.Content.FileProvider.GetUriForFile(this, authority, file);

        var intent = new Intent(Intent.ActionView);
        intent.SetDataAndType(contentUri, "application/vnd.android.package-archive");
        intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.NewTask);
        StartActivity(intent);
    }

    public async Task<string?> PickBackupZipAsync()
        => await PickFileAsync("application/zip", BackupMimeTypes, ".zip");

    public async Task<string?> PickGenoaPackAsync()
        => await PickFileAsync("*/*", null, ".zip");

    public async Task<string?> PickMinecraftJarAsync()
        => await PickFileAsync("*/*", null, ".jar");

    private async Task<string?> PickFileAsync(string mimeType, string[]? extraMimeTypes, string extension)
    {
        _filePickTcs?.TrySetCanceled();
        _filePickTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _filePickExtension = extension;

        var intent = new Intent(Intent.ActionOpenDocument);
        intent.AddCategory(Intent.CategoryOpenable);
        intent.SetType(mimeType);
        if (extraMimeTypes is { Length: > 0 })
        {
            intent.PutExtra(Intent.ExtraMimeTypes, extraMimeTypes);
        }

        StartActivityForResult(intent, RequestFilePickCode);
        return await _filePickTcs.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);

        if (requestCode != RequestFilePickCode)
        {
            return;
        }

        var tokenSource = _filePickTcs;
        var extension = _filePickExtension;
        _filePickTcs = null;
        if (tokenSource is null)
        {
            return;
        }

        if (resultCode is not Result.Ok || data?.Data is null)
        {
            tokenSource.TrySetResult(null);
            return;
        }

        try
        {
            var uri = data.Data;
            var cacheDir = CacheDir?.AbsolutePath ?? FilesDir?.AbsolutePath ?? Path.GetTempPath();
            var targetPath = Path.Combine(cacheDir, $"import-{Guid.NewGuid():N}{extension}");
            using var input = ContentResolver?.OpenInputStream(uri);
            if (input is null)
            {
                tokenSource.TrySetResult(null);
                return;
            }

            using var output = File.Create(targetPath);
            input.CopyTo(output);
            tokenSource.TrySetResult(targetPath);
        }
        catch (Exception exception)
        {
            tokenSource.TrySetException(exception);
        }
    }
}
