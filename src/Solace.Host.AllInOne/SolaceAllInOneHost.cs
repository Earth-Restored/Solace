using System.Globalization;
using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Solace.ApiServer;
using Solace.AuthServer;
using Solace.Buildplate.Launcher;
using Solace.Buildplate.ServerSetup;
using Solace.Buildplate.Updater;
using Solace.Cdn;
using Solace.Common;
using Solace.Db.Setup;
using Solace.EventBus.Server;
using Solace.Locator;
using Solace.ObjectStore.Server;
using Solace.ServiceDefaults;
using Solace.TappablesGenerator;
using Solace.TileRenderer;
using Solace.WebPortal;

namespace Solace.Host.AllInOne;

public sealed partial class SolaceAllInOneHost : IAsyncDisposable
{
    private readonly SolaceAllInOneOptions _options;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<SolaceAllInOneHost> _logger;
    private readonly List<HostedServiceHandle> _startedServices = [];
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private bool _started;

    public SolaceAllInOneHost(SolaceAllInOneOptions options, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        _options = options;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<SolaceAllInOneHost>();
    }

    public event EventHandler<SolaceHostStatusEventArgs>? StatusChanged;

    public bool IsRunning => _started;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (_started)
            {
                return;
            }

            GlobalLoggerFactory.Initialize(_loggerFactory);

            var dataDir = Path.GetFullPath(_options.DataDirectory);
            var objectStoreDir = Path.Combine(dataDir, "object_store");
            var dataProtectionKeysDir = Path.Combine(dataDir, "dataprotection-keys");
            var tmpDir = Path.Combine(dataDir, "tmp");
            var staticDataPath = Path.GetFullPath(_options.StaticDataPath);

            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(objectStoreDir);
            Directory.CreateDirectory(dataProtectionKeysDir);
            Directory.CreateDirectory(tmpDir);

            var bindAddress = _options.GetBindIPAddress();
            var eventBusUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.EventBusPort}");
            var objectStoreUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.ObjectStorePort}");
            var apiServerInternalUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.ApiServerPort}");
            var cdnInternalUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.CdnPort}");
            var authServerInternalUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.AuthServerPort}");
            var webPortalInternalUrl = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{_options.WebPortalPort}");

            var earthDbConn = _options.BuildConnectionString(_options.EarthDbName);
            var playfabDbConn = _options.BuildConnectionString(_options.PlayfabDbName);
            var webPortalDbConn = _options.BuildConnectionString(_options.WebPortalDbName);

            try
            {
                // 1. Core internal infrastructure: EventBus + ObjectStore (HTTP/2 gRPC)
                ReportStatus("Starting EventBus...");
                _startedServices.Add(await EventBusServerHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = IPAddress.Loopback,
                        ListenPort = _options.EventBusPort,
                        ListenProtocols = HttpProtocols.Http2,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                    },
                    cancellationToken));

                ReportStatus("Starting ObjectStore...");
                _startedServices.Add(await ObjectStoreServerHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = IPAddress.Loopback,
                        ListenPort = _options.ObjectStorePort,
                        ListenProtocols = HttpProtocols.Http2,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["DataDirectory"] = objectStoreDir,
                        },
                    },
                    cancellationToken));

                // 2. Optional buildplate server setup + updater + launcher
                if (_options.EnableBuildplates)
                {
                    if (!_options.AcceptMinecraftEula)
                    {
                        LogBuildplatesSkippedNoEula(_logger);
                    }
                    else
                    {
                        ReportStatus("Preparing buildplate server template...");
                        await BuildplateServerSetupHost.RunAsync(
                            new SolaceServiceHostOptions
                            {
                                EnvironmentName = _options.EnvironmentName,
                                LoggerFactory = _loggerFactory,
                                DisableOpenTelemetry = _options.DisableOpenTelemetry,
                                Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                                {
                                    ["AcceptMinecraftEula"] = "true",
                                    ["StaticDataPath"] = staticDataPath,
                                    ["JavaExecutable"] = _options.JavaExecutable,
                                    ["JavaOptions"] = _options.SetupJavaOptions,
                                },
                            },
                            cancellationToken);

                        if (_options.EnableBuildplateUpdater)
                        {
                            ReportStatus("Starting BuildplateUpdater...");
                            _startedServices.Add(await BuildplateUpdaterHost.StartAsync(
                                new SolaceServiceHostOptions
                                {
                                    EnvironmentName = _options.EnvironmentName,
                                    LoggerFactory = _loggerFactory,
                                    DisableOpenTelemetry = _options.DisableOpenTelemetry,
                                    Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                                    {
                                        ["AcceptMinecraftEula"] = "true",
                                        ["StaticDataPath"] = staticDataPath,
                                        ["TempDirectory"] = Path.Combine(tmpDir, "buildplate-updater"),
                                        ["JavaExecutable"] = _options.JavaExecutable,
                                        ["JavaOptions"] = _options.UpdaterJavaOptions,
                                        ["services:event-bus:http:0"] = eventBusUrl,
                                    },
                                },
                                cancellationToken));
                        }

                        ReportStatus("Starting BuildplateLauncher...");
                        _startedServices.Add(await BuildplateLauncherHost.StartAsync(
                            new SolaceServiceHostOptions
                            {
                                EnvironmentName = _options.EnvironmentName,
                                LoggerFactory = _loggerFactory,
                                DisableOpenTelemetry = _options.DisableOpenTelemetry,
                                Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                                {
                                    ["AcceptMinecraftEula"] = "true",
                                    ["StaticDataPath"] = staticDataPath,
                                    ["PublicEndpoint"] = _options.GetBuildplatePublicHost(),
                                    ["BaseInstancePublicPort"] = _options.BuildplateBasePort.ToString(CultureInfo.InvariantCulture),
                                    ["FountainBridgeJarName"] = _options.FountainBridgeJarName,
                                    ["FabricJarName"] = _options.FabricJarName,
                                    ["ConnectorPluginJarName"] = _options.ConnectorPluginJarName,
                                    ["RuntimeDirectory"] = Path.Combine(tmpDir, "solace-server-runtime"),
                                    ["JavaExecutable"] = _options.JavaExecutable,
                                    ["FabricJavaOptions"] = _options.FabricJavaOptions,
                                    ["BridgeJavaOptions"] = _options.BridgeJavaOptions,
                                    ["services:event-bus:http:0"] = eventBusUrl,
                                },
                            },
                            cancellationToken));
                    }
                }

                // 3. Migrate databases once before starting DB-backed services
                ReportStatus("Migrating databases...");
                await DbSetupHost.RunAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["ConnectionStrings:EarthDb"] = earthDbConn,
                            ["ConnectionStrings:PlayfabDb"] = playfabDbConn,
                            ["ConnectionStrings:WebPortalDb"] = webPortalDbConn,
                        },
                    },
                    cancellationToken);

                // 4. Primary HTTP & DB-backed services
                ReportStatus("Starting AuthServer...");
                var authWebRoot = !string.IsNullOrWhiteSpace(_options.AuthServerWebRootPath)
                    ? Path.GetFullPath(_options.AuthServerWebRootPath)
                    : Path.Combine(AppContext.BaseDirectory, "auth-wwwroot");

                _startedServices.Add(await AuthServerHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = bindAddress,
                        ListenPort = _options.AuthServerPort,
                        WebRootPath = Directory.Exists(authWebRoot) ? authWebRoot : null,
                        DataProtectionKeysDirectory = dataProtectionKeysDir,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["ConnectionStrings:EarthDb"] = earthDbConn,
                            ["ConnectionStrings:PlayfabDb"] = playfabDbConn,
                            ["StaticDataPath"] = staticDataPath,
                            ["services:event-bus:http:0"] = eventBusUrl,
                            ["services:web-portal:http:0"] = webPortalInternalUrl,
                            ["PublicEndpoints:WebPortal"] = _options.GetPublicWebPortalUrl(),
                            ["Oidc:ClientId"] = _options.OidcClientId,
                            ["Oidc:ClientSecret"] = _options.OidcClientSecret,
                            ["Oidc:DisplayName"] = _options.OidcDisplayName,
                            ["Oidc:AllowInsecure"] = _options.OidcAllowInsecure.ToString(),
                            ["Captcha:Provider"] = "NoOp",
                            ["SkinPackEncryptionKey"] = _options.SkinPackEncryptionKey,
                            ["Authentication:Login:SoapHeaderValidityMinutes"] = "1",
                            ["Authentication:Login:UserTokenValidityMinutes"] = "10080",
                            ["Authentication:Login:DeviceTokenValidityMinutes"] = "1",
                            ["Authentication:Login:XboxTokenValidityMinutes"] = "10080",
                            ["Authentication:XboxLive:TokenValidityMinutes"] = "10080",
                            ["Authentication:PlayfabApi:EntityTokenValidityMinutes"] = "1440",
                            ["Authentication:PlayfabApi:SessionTicketValidityMinutes"] = "1440",
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting ApiServer...");
                _startedServices.Add(await ApiServerHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = bindAddress,
                        ListenPort = _options.ApiServerPort,
                        DataProtectionKeysDirectory = dataProtectionKeysDir,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["ConnectionStrings:EarthDb"] = earthDbConn,
                            ["ConnectionStrings:PlayfabDb"] = playfabDbConn,
                            ["StaticDataPath"] = staticDataPath,
                            ["FixUpBuildplatesOnImport"] = _options.FixUpBuildplatesOnImport.ToString(),
                            ["Authentication:LocalLoginOnly"] = _options.LocalLoginOnly.ToString(),
                            ["Challenges:ResetDailyLoginStreakOnMissedDay"] = _options.ResetDailyLoginStreakOnMissedDay.ToString(),
                            ["Challenges:TappableChallengeDropChance"] = _options.TappableChallengeDropChance.ToString(CultureInfo.InvariantCulture),
                            ["services:event-bus:http:0"] = eventBusUrl,
                            ["services:object-store:http:0"] = objectStoreUrl,
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting Cdn...");
                _startedServices.Add(await CdnHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = bindAddress,
                        ListenPort = _options.CdnPort,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["ConnectionStrings:EarthDb"] = earthDbConn,
                            ["StaticDataPath"] = staticDataPath,
                            ["services:event-bus:http:0"] = eventBusUrl,
                            ["services:object-store:http:0"] = objectStoreUrl,
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting Locator...");
                _startedServices.Add(await LocatorHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = bindAddress,
                        ListenPort = _options.LocatorPort,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["services:api-server:http:0"] = apiServerInternalUrl,
                            ["services:cdn:http:0"] = cdnInternalUrl,
                            ["PublicEndpoints:ApiServer"] = _options.ApiServerPublicEndpoint,
                            ["PublicEndpoints:Cdn"] = _options.CdnPublicEndpoint,
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting TappablesGenerator...");
                _startedServices.Add(await TappablesGeneratorHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["StaticDataPath"] = staticDataPath,
                            ["services:event-bus:http:0"] = eventBusUrl,
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting TileRenderer...");
                _startedServices.Add(await TileRendererHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["StaticDataPath"] = staticDataPath,
                            ["TileSource:TileJsonUrl"] = _options.TileJsonUrl,
                            ["TileSource:TileDatabaseConnectionString"] = _options.TileDatabaseConnectionString,
                            ["services:event-bus:http:0"] = eventBusUrl,
                        },
                    },
                    cancellationToken));

                ReportStatus("Starting WebPortal...");
                _startedServices.Add(await WebPortalHost.StartAsync(
                    new SolaceServiceHostOptions
                    {
                        EnvironmentName = _options.EnvironmentName,
                        LoggerFactory = _loggerFactory,
                        ListenAddress = bindAddress,
                        ListenPort = _options.WebPortalPort,
                        ContentRootPath = _options.WebPortalContentRootPath,
                        WebRootPath = _options.WebPortalWebRootPath,
                        DataProtectionKeysDirectory = dataProtectionKeysDir,
                        DisableOpenTelemetry = _options.DisableOpenTelemetry,
                        Configuration = new Dictionary<string, string?>(StringComparer.Ordinal)
                        {
                            ["ConnectionStrings:EarthDb"] = earthDbConn,
                            ["ConnectionStrings:PlayfabDb"] = playfabDbConn,
                            ["ConnectionStrings:WebPortalDb"] = webPortalDbConn,
                            ["StaticDataPath"] = staticDataPath,
                            ["PORT_SELF"] = _options.WebPortalPort.ToString(CultureInfo.InvariantCulture),
                            ["services:auth-server:http:0"] = authServerInternalUrl,
                            ["services:event-bus:http:0"] = eventBusUrl,
                            ["services:object-store:http:0"] = objectStoreUrl,
                            ["PublicEndpoints:WebPortal"] = _options.GetPublicWebPortalUrl(),
                            ["PublicEndpoints:Locator"] = _options.GetPublicLocatorUrl(),
                            ["PublicEndpoints:AuthServer"] = _options.GetPublicAuthServerUrl(),
                            ["Oidc:SigningCertPath"] = _options.OidcSigningCertPath,
                            ["Oidc:SigningCertPassword"] = _options.OidcSigningCertPassword,
                            ["Oidc:EncryptionCertPath"] = _options.OidcEncryptionCertPath,
                            ["Oidc:EncryptionCertPassword"] = _options.OidcEncryptionCertPassword,
                            ["Oidc:AuthServer:ClientId"] = _options.OidcClientId,
                            ["Oidc:AuthServer:ClientSecret"] = _options.OidcClientSecret,
                            ["Oidc:AuthServer:DisplayName"] = _options.OidcDisplayName,
                            ["Oidc:AuthServer:AllowInsecure"] = _options.OidcAllowInsecure.ToString(),
                            ["Captcha:Provider"] = "NoOp",
                            ["InitialAdminPassword"] = _options.InitialAdminPassword,
                            ["AdminAccountPassword"] = _options.AdminAccountPassword,
                            ["BuildplatePreview:Enabled"] = _options.BuildplatePreviewEnabled.ToString(),
                            ["BuildplatePreview:GenerationMaxConcurrency"] = _options.BuildplatePreviewMaxConcurrency.ToString(CultureInfo.InvariantCulture),
                            ["FixUpBuildplatesOnImport"] = _options.FixUpBuildplatesOnImport.ToString(),
                            ["Postgres:PgDumpPath"] = _options.PgDumpPath,
                            ["Postgres:PgRestorePath"] = _options.PgRestorePath,
                            ["Postgres:LibraryPath"] = _options.PostgresLibraryPath,
                            ["Postgres:LdPreload"] = _options.PostgresLdPreload,
                        },
                    },
                    cancellationToken));

                _started = true;
                ReportStatus("Running");
                if (_logger.IsEnabled(LogLevel.Information))
                {
                    var webPortalPublic = _options.GetPublicWebPortalUrl();
                    var locatorPublic = _options.GetPublicLocatorUrl();
                    var authPublic = _options.GetPublicAuthServerUrl();
                    var apiPublic = _options.GetPublicApiServerUrl();
                    var cdnPublic = _options.GetPublicCdnUrl();
                    LogAllServicesStarted(
                        _logger,
                        webPortalPublic,
                        locatorPublic,
                        authPublic,
                        apiPublic,
                        cdnPublic);
                }
            }
            catch
            {
                await StopStartedServicesAsync(CancellationToken.None);
                throw;
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (!_started && _startedServices.Count == 0)
            {
                return;
            }

            ReportStatus("Stopping...");
            await StopStartedServicesAsync(cancellationToken);
            _started = false;
            ReportStatus("Stopped");
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None);
        _lifecycleLock.Dispose();
    }

    private async Task StopStartedServicesAsync(CancellationToken cancellationToken)
    {
        for (var i = _startedServices.Count - 1; i >= 0; i--)
        {
            var handle = _startedServices[i];
            try
            {
                LogStoppingService(_logger, handle.ServiceName);
                using var stopTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stopTimeoutCts.CancelAfter(TimeSpan.FromSeconds(5));
                await handle.StopAsync(stopTimeoutCts.Token);
            }
            catch (Exception exception)
            {
                LogStopServiceError(_logger, handle.ServiceName, exception);
            }
        }

        _startedServices.Clear();
    }

    private void ReportStatus(string status)
    {
        LogStatusChanged(_logger, status);
        StatusChanged?.Invoke(this, new SolaceHostStatusEventArgs(status));
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Solace All-In-One status: {Status}")]
    private static partial void LogStatusChanged(ILogger logger, string Status);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Buildplates are enabled but AcceptMinecraftEula is false; skipping buildplate services")]
    private static partial void LogBuildplatesSkippedNoEula(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Solace All-In-One started. WebPortal={WebPortal}, Locator={Locator}, Auth={Auth}, Api={Api}, Cdn={Cdn}")]
    private static partial void LogAllServicesStarted(ILogger logger, string WebPortal, string Locator, string Auth, string Api, string Cdn);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stopping {ServiceName}...")]
    private static partial void LogStoppingService(ILogger logger, string ServiceName);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error stopping {ServiceName}")]
    private static partial void LogStopServiceError(ILogger logger, string ServiceName, Exception exception);
}
