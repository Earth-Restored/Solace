using System.Globalization;
using System.Net;

namespace Solace.Host.AllInOne;

public sealed class SolaceAllInOneOptions
{
    public string EnvironmentName { get; set; } = "Production";

    // PostgreSQL
    public string PostgresHost { get; set; } = "127.0.0.1";
    public int PostgresPort { get; set; } = 5432;
    public string PostgresUsername { get; set; } = "postgres";
    public string PostgresPassword { get; set; } = "postgres";
    public string EarthDbName { get; set; } = "EarthDb";
    public string PlayfabDbName { get; set; } = "PlayfabDb";
    public string WebPortalDbName { get; set; } = "WebPortalDb";
    public string? PgDumpPath { get; set; }
    public string? PgRestorePath { get; set; }
    public string? PostgresLibraryPath { get; set; }
    public string? PostgresLdPreload { get; set; }

    // Paths
    public string StaticDataPath { get; set; } = "staticdata";
    public string DataDirectory { get; set; } = "data";
    public string? AuthServerWebRootPath { get; set; }
    public string? WebPortalContentRootPath { get; set; }
    public string? WebPortalWebRootPath { get; set; }

    // Networking & Ports (localhost-only default & all > 1024 for non-root / Android compatibility)
    public string BindAddress { get; set; } = "127.0.0.1";
    public string PublicHost { get; set; } = "127.0.0.1";
    public int EventBusPort { get; set; } = 5051;
    public int ObjectStorePort { get; set; } = 5052;
    public int WebPortalPort { get; set; } = 5000;
    public int LocatorPort { get; set; } = 8080;
    public int AuthServerPort { get; set; } = 8088;
    public int ApiServerPort { get; set; } = 8089;
    public int CdnPort { get; set; } = 8090;
    public int BuildplateBasePort { get; set; } = 19132;

    // Optional explicit public endpoint overrides
    public string? WebPortalPublicEndpoint { get; set; }
    public string? LocatorPublicEndpoint { get; set; }
    public string? AuthServerPublicEndpoint { get; set; }
    public string? ApiServerPublicEndpoint { get; set; }
    public string? CdnPublicEndpoint { get; set; }
    public string? BuildplatePublicEndpoint { get; set; }

    // Auth & OIDC
    public bool LocalLoginOnly { get; set; } = true;
    public string OidcClientId { get; set; } = "solace-auth-server";
    public string OidcClientSecret { get; set; } = "development_secret_change_in_prod";
    public string OidcDisplayName { get; set; } = "Solace";
    public bool OidcAllowInsecure { get; set; } = true;
    public string? OidcSigningCertPath { get; set; }
    public string? OidcSigningCertPassword { get; set; }
    public string? OidcEncryptionCertPath { get; set; }
    public string? OidcEncryptionCertPassword { get; set; }
    public string SkinPackEncryptionKey { get; set; } = "EarthRestoredCustomSkinPackKey01";
    public string? InitialAdminPassword { get; set; }
    public string? AdminAccountPassword { get; set; }

    // Buildplates & Java
    public bool EnableBuildplates { get; set; } = true;
    public bool EnableBuildplateUpdater { get; set; } = true;
    public bool AcceptMinecraftEula { get; set; }
    public bool FixUpBuildplatesOnImport { get; set; }
    public string? JavaExecutable { get; set; }
    public string? SetupJavaOptions { get; set; }
    public string? UpdaterJavaOptions { get; set; }
    public string? FabricJavaOptions { get; set; }
    public string? BridgeJavaOptions { get; set; }
    public string FountainBridgeJarName { get; set; } = "fountain-{{version}}-SNAPSHOT-jar-with-dependencies.jar";
    public string FabricJarName { get; set; } = "server-{{version}}.jar";
    public string ConnectorPluginJarName { get; set; } = "buildplate-connector-plugin-{{version}}-SNAPSHOT-jar-with-dependencies.jar";

    // Challenges
    public bool ResetDailyLoginStreakOnMissedDay { get; set; } = true;
    public double TappableChallengeDropChance { get; set; } = 0.2;

    // TileRenderer & WebPortal
    public string TileJsonUrl { get; set; } = "https://tiles.openfreemap.org/planet";
    public string? TileDatabaseConnectionString { get; set; }
    public bool BuildplatePreviewEnabled { get; set; } = true;
    public int BuildplatePreviewMaxConcurrency { get; set; } = 1;
    public bool DisableOpenTelemetry { get; set; } = true;

    public IPAddress GetBindIPAddress()
        => IPAddress.TryParse(BindAddress, out var parsed) ? parsed : IPAddress.Any;

    public string BuildConnectionString(string databaseName)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"Host={PostgresHost};Port={PostgresPort};Username={PostgresUsername};Password={PostgresPassword};Database={databaseName}");

    public string GetPublicWebPortalUrl()
        => string.IsNullOrWhiteSpace(WebPortalPublicEndpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"http://{PublicHost}:{WebPortalPort}")
            : WebPortalPublicEndpoint;

    public string GetPublicLocatorUrl()
        => string.IsNullOrWhiteSpace(LocatorPublicEndpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"http://{PublicHost}:{LocatorPort}")
            : LocatorPublicEndpoint;

    public string GetPublicAuthServerUrl()
        => string.IsNullOrWhiteSpace(AuthServerPublicEndpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"http://{PublicHost}:{AuthServerPort}")
            : AuthServerPublicEndpoint;

    public string GetPublicApiServerUrl()
        => string.IsNullOrWhiteSpace(ApiServerPublicEndpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"http://{PublicHost}:{ApiServerPort}")
            : ApiServerPublicEndpoint;

    public string GetPublicCdnUrl()
        => string.IsNullOrWhiteSpace(CdnPublicEndpoint)
            ? string.Create(CultureInfo.InvariantCulture, $"http://{PublicHost}:{CdnPort}")
            : CdnPublicEndpoint;

    public string GetBuildplatePublicHost()
        => string.IsNullOrWhiteSpace(BuildplatePublicEndpoint)
            ? PublicHost
            : BuildplatePublicEndpoint;
}
