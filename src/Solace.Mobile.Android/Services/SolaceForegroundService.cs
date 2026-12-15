using Android.Content;
using Android.Content.PM;
using Android.OS;
using Microsoft.Extensions.Logging;
using Solace.Host.AllInOne;

namespace Solace.Mobile.Android.Services;

[Service(
    Name = "com.github.earth_restored.solace_server.SolaceForegroundService",
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeSpecialUse)]
public sealed class SolaceForegroundService : Service
{
    public const string ActionStart = "com.github.earth_restored.solace_server.action.START";
    public const string ActionStop = "com.github.earth_restored.solace_server.action.STOP";

    private const string ChannelId = "solace_server_channel";
    private const int NotificationId = 1001;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private CancellationTokenSource? _runCts;
    private PostgresProcessManager? _postgres;
    private SolaceAllInOneHost? _host;
    private ILoggerFactory? _loggerFactory;
    private PowerManager.WakeLock? _wakeLock;

    public override IBinder? OnBind(Intent? intent)
        => null;

    public override void OnCreate()
    {
        base.OnCreate();
        EnsureNotificationChannel();
    }

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        var action = intent?.Action ?? ActionStart;

        if (action == ActionStop)
        {
            _ = Task.Run(StopServerAndSelfAsync);
            return StartCommandResult.NotSticky;
        }

        StartInForeground("Starting Solace Server...");
        _ = Task.Run(StartServerAsync);
        return StartCommandResult.Sticky;
    }

    public override void OnDestroy()
    {
        try
        {
            StopServerCoreAsync().GetAwaiter().GetResult();
        }
        catch
        {
        }

        base.OnDestroy();
    }

    private async Task StartServerAsync()
    {
        await _lifecycleGate.WaitAsync();

        try
        {
            if (_host is not null || _postgres is not null)
            {
                return;
            }

            var controller = SolaceServerController.Instance;
            _runCts = new CancellationTokenSource();
            var ct = _runCts.Token;

            AcquireWakeLock();

            var filesDir = FilesDir?.AbsolutePath ?? throw new InvalidOperationException("FilesDir unavailable.");
            var cacheDir = CacheDir?.AbsolutePath ?? Path.Combine(filesDir, "cache");
            var nativeLibDir = ApplicationInfo?.NativeLibraryDir ?? throw new InvalidOperationException("NativeLibraryDir unavailable.");

            Directory.CreateDirectory(filesDir);
            Directory.CreateDirectory(cacheDir);
            System.Environment.CurrentDirectory = filesDir;

            // 1. Extract bundled assets
            controller.UpdateStatus(MobileServerState.ExtractingAssets, "Extracting server assets...");
            UpdateNotification("Extracting server assets...");
            await AndroidAssetExtractor.EnsureAssetsExtractedAsync(this, filesDir, controller.AppendLog, ct);

            // 2. Load / auto-generate mobile settings
            var settings = MobileSettingsStore.LoadOrCreate(filesDir);

            // 3. Start PostgreSQL 18
            controller.UpdateStatus(MobileServerState.StartingPostgres, "Starting PostgreSQL 18...");
            UpdateNotification("Starting PostgreSQL 18...");
            _postgres = new PostgresProcessManager(
                nativeLibDir,
                filesDir,
                cacheDir,
                settings.PostgresPassword,
                port: 5432,
                controller.AppendLog);
            await _postgres.StartAsync(ct);

            // 4. Start SolaceAllInOneHost in-process
            controller.UpdateStatus(MobileServerState.StartingServices, "Starting Solace services...");
            UpdateNotification("Starting Solace services...");

            _loggerFactory = controller.CreateLoggerFactory();

            var dataDir = Path.Combine(filesDir, "data");
            var staticDataDir = Path.Combine(filesDir, "staticdata");
            var authWwwRoot = Path.Combine(filesDir, "auth-wwwroot");
            var webPortalContentRoot = Path.Combine(filesDir, "webportal");
            var webPortalWwwRoot = Path.Combine(webPortalContentRoot, "wwwroot");

            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(staticDataDir);

            var hasJava = JavaRuntimeManager.IsInstalled(nativeLibDir, filesDir);
            var enableBuildplates = settings.EnableBuildplates && hasJava;
            if (enableBuildplates)
            {
                JavaRuntimeManager.ConfigureProcessEnvironment(nativeLibDir, filesDir, cacheDir);
            }
            else if (settings.EnableBuildplates && !hasJava)
            {
                controller.AppendLog("[WRN] Buildplates requested, but Android JRE 21 is not installed; starting server with Buildplates disabled.");
            }

            var options = new SolaceAllInOneOptions
            {
                EnvironmentName = "Production",
                PostgresHost = "127.0.0.1",
                PostgresPort = 5432,
                PostgresUsername = "postgres",
                PostgresPassword = settings.PostgresPassword,
                PgDumpPath = _postgres.PgDumpPath,
                PgRestorePath = _postgres.PgRestorePath,
                PostgresLibraryPath = nativeLibDir,
                PostgresLdPreload = _postgres.LdPreloadPath,
                StaticDataPath = staticDataDir,
                DataDirectory = dataDir,
                AuthServerWebRootPath = Directory.Exists(authWwwRoot) ? authWwwRoot : null,
                WebPortalContentRootPath = Directory.Exists(webPortalContentRoot) ? webPortalContentRoot : null,
                WebPortalWebRootPath = Directory.Exists(webPortalWwwRoot) ? webPortalWwwRoot : null,
                BindAddress = "127.0.0.1",
                PublicHost = "127.0.0.1",
                EventBusPort = 5051,
                ObjectStorePort = 5052,
                WebPortalPort = 5000,
                LocatorPort = 8080,
                AuthServerPort = 8088,
                ApiServerPort = 8089,
                CdnPort = 8090,
                BuildplateBasePort = 19132,
                LocalLoginOnly = true,
                OidcClientId = "solace-auth-server",
                OidcClientSecret = settings.OidcClientSecret,
                OidcAllowInsecure = true,
                OidcSigningCertPassword = settings.OidcCertPassword,
                OidcEncryptionCertPassword = settings.OidcCertPassword,
                SkinPackEncryptionKey = settings.SkinPackEncryptionKey,
                InitialAdminPassword = settings.InitialAdminPassword,
                EnableBuildplates = enableBuildplates,
                EnableBuildplateUpdater = false,
                AcceptMinecraftEula = settings.AcceptMinecraftEula,
                ResetDailyLoginStreakOnMissedDay = settings.ResetDailyLoginStreakOnMissedDay,
                TappableChallengeDropChance = settings.TappableChallengeDropChance,
                JavaExecutable = hasJava ? JavaRuntimeManager.GetLauncherPath(nativeLibDir) : null,
                SetupJavaOptions = JavaRuntimeManager.SetupJavaOptions,
                UpdaterJavaOptions = JavaRuntimeManager.UpdaterJavaOptions,
                FabricJavaOptions = JavaRuntimeManager.BuildFabricJavaOptions(settings.BuildplateMaxMemoryMb),
                BridgeJavaOptions = JavaRuntimeManager.BridgeJavaOptions,
                BuildplatePreviewMaxConcurrency = 1,
                DisableOpenTelemetry = true,
            };

            _host = new SolaceAllInOneHost(options, _loggerFactory);
            _host.StatusChanged += (_, args) =>
            {
                controller.AppendLog($"[host] {args.Status}");
            };

            await _host.StartAsync(ct);

            controller.UpdateStatus(MobileServerState.Running, "Running on 127.0.0.1 (WebPortal :5000, Locator :8080)");
            UpdateNotification("Running on localhost — WebPortal :5000");
        }
        catch (System.OperationCanceledException)
        {
            SolaceServerController.Instance.UpdateStatus(MobileServerState.Stopped, "Startup cancelled.");
            await StopServerCoreAsync();
            StopSelf();
        }
        catch (Exception exception)
        {
            SolaceServerController.Instance.AppendLog($"[ERR] Fatal startup error: {exception}");
            SolaceServerController.Instance.UpdateStatus(MobileServerState.Faulted, $"Failed: {exception.Message}");
            UpdateNotification($"Error: {exception.Message}");
            await StopServerCoreAsync();
            StopSelf();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    private async Task StopServerAndSelfAsync()
    {
        await _lifecycleGate.WaitAsync();
        try
        {
            SolaceServerController.Instance.UpdateStatus(MobileServerState.Stopping, "Stopping Solace Server...");
            UpdateNotification("Stopping Solace Server...");
            await StopServerCoreAsync();
            SolaceServerController.Instance.UpdateStatus(MobileServerState.Stopped, "Stopped");
        }
        finally
        {
            _lifecycleGate.Release();
            StopForeground(StopForegroundFlags.Remove);
            StopSelf();
        }
    }

    private async Task StopServerCoreAsync()
    {
        try
        {
            _runCts?.Cancel();
        }
        catch
        {
        }

        if (_host is not null)
        {
            try
            {
                await _host.StopAsync();
                await _host.DisposeAsync();
            }
            catch (Exception exception)
            {
                SolaceServerController.Instance.AppendLog($"[WRN] Host stop warning: {exception.Message}");
            }

            _host = null;
        }

        if (_postgres is not null)
        {
            try
            {
                await _postgres.StopAsync();
            }
            catch (Exception exception)
            {
                SolaceServerController.Instance.AppendLog($"[WRN] Postgres stop warning: {exception.Message}");
            }

            _postgres = null;
        }

        _loggerFactory?.Dispose();
        _loggerFactory = null;

        _runCts?.Dispose();
        _runCts = null;

        ReleaseWakeLock();
    }

    private void AcquireWakeLock()
    {
        try
        {
            if (_wakeLock is { IsHeld: true })
            {
                return;
            }

            var pm = GetSystemService(PowerService) as PowerManager;
            _wakeLock = pm?.NewWakeLock(WakeLockFlags.Partial, "Solace:ServerWakeLock");
            _wakeLock?.Acquire();
        }
        catch
        {
        }
    }

    private void ReleaseWakeLock()
    {
        try
        {
            if (_wakeLock is { IsHeld: true })
            {
                _wakeLock.Release();
            }
        }
        catch
        {
        }
        finally
        {
            _wakeLock = null;
        }
    }

    private void EnsureNotificationChannel()
    {
        if (Build.VERSION.SdkInt < BuildVersionCodes.O)
        {
            return;
        }

        var nm = GetSystemService(NotificationService) as NotificationManager;
        if (nm?.GetNotificationChannel(ChannelId) is not null)
        {
            return;
        }

        var channel = new NotificationChannel(ChannelId, "Solace Server", NotificationImportance.Low)
        {
            Description = "Keeps the local Solace server and PostgreSQL running in the background.",
        };
        nm?.CreateNotificationChannel(channel);
    }

    private void StartInForeground(string contentText)
    {
        var notification = BuildNotification(contentText);

        if (OperatingSystem.IsAndroidVersionAtLeast(34))
        {
            StartForeground(NotificationId, notification, ForegroundService.TypeSpecialUse);
        }
        else
        {
            StartForeground(NotificationId, notification);
        }
    }

    private void UpdateNotification(string contentText)
    {
        var nm = GetSystemService(NotificationService) as NotificationManager;
        nm?.Notify(NotificationId, BuildNotification(contentText));
    }

    private Notification BuildNotification(string contentText)
    {
        var openIntent = new Intent(this, typeof(MainActivity));
        openIntent.SetFlags(ActivityFlags.SingleTop | ActivityFlags.ClearTop);
        var openPending = PendingIntent.GetActivity(
            this,
            0,
            openIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var stopIntent = new Intent(this, typeof(SolaceForegroundService));
        stopIntent.SetAction(ActionStop);
        var stopPending = PendingIntent.GetService(
            this,
            1,
            stopIntent,
            PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Immutable);

        var builder = new Notification.Builder(this, ChannelId);

        return builder
            .SetContentTitle("Solace Server")
            .SetContentText(contentText)
            .SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay)
            .SetOngoing(true)
            .SetContentIntent(openPending)
            .AddAction(new Notification.Action.Builder(
                global::Android.Resource.Drawable.IcMediaPause,
                "Stop",
                stopPending).Build())
            .Build();
    }
}
