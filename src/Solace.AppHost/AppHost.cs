using System.Globalization;
using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Solace.AppHost;

#pragma warning disable MA0048 // File name must match type name
var builder = DistributedApplication.CreateBuilder(args);
#pragma warning restore MA0048 // File name must match type name

var migrationMode = builder.Configuration.GetValue<bool>("migration-mode");
var testMode = builder.Configuration.GetValue<bool>("TestMode");
var useFakeTime = builder.Configuration.GetValue<bool>("App:Testing:UseFakeTime");

builder.AddDockerComposeEnvironment("solace-prod")
    .WithProperties(env =>
    {
        env.DashboardEnabled = false;
    })
    .ConfigureComposeFile(composeFile =>
    {
        foreach (var service in composeFile.Services.Values)
        {
            foreach (var (depName, dep) in service.DependsOn)
            {
                if (composeFile.Services.TryGetValue(depName, out var depService) && depService.Healthcheck is not null)
                {
                    dep.Condition = "service_healthy";
                }
            }
        }
    });

var postgres = builder.AddPostgres("postgres")
    .WithArgs("-c", "max_connections=500")
    .WithPgAdmin()
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.Healthcheck = new Aspire.Hosting.Docker.Resources.ServiceNodes.Healthcheck
        {
            Test = ["CMD-SHELL", "pg_isready -U postgres -h 127.0.0.1"],
            Interval = "2s",
            Timeout = "5s",
            Retries = 15,
            StartPeriod = "5s",
        };
    });

if (builder.Configuration.GetValue("UseVolumes", true))
{
    var volumeName = builder.Configuration.GetValue<string?>("PostgresVolumeName", null);
    postgres.WithDataVolume(string.IsNullOrWhiteSpace(volumeName) ? null : volumeName);
}

var earthDb = postgres.AddDatabase("EarthDb");
var playfabDb = postgres.AddDatabase("PlayfabDb");
var webPortalDb = postgres.AddDatabase("WebPortalDb");

var objectStoreDataDirectory = builder.Configuration.GetValue<string>("ObjectStore:DataDirectory", "data/object_store");
if (builder.Configuration.GetValue<bool>("Shared:ResolvePaths", false))
{
    objectStoreDataDirectory = Path.GetFullPath(objectStoreDataDirectory);
}

var objectStore = builder.AddDotnetProject("object-store", "../Solace.ObjectStore.Server")
    .WithHttpEndpoint(name: "http")
    .WithHealthCheck("object-store-health-check")
    .WithEnvironment("DataDirectory", objectStoreDataDirectory)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "object-store-volume",
            Type = "bind",
            Source = objectStoreDataDirectory,
            Target = "/app/data/object_store",
            ReadOnly = false,
        });

        service.Environment["DataDirectory"] = "/app/data/object_store";
        service.Healthcheck = CreateHealthcheck("ObjectStoreServer", isAot: true, useHttp2: true);
    });

builder.Services.AddHealthChecks()
    .AddAsyncCheck("object-store-health-check", async (cancellationToken) =>
    {
        var endpoint = objectStore.GetEndpoint("http");
        var healthUrl = $"{endpoint.Url}/health";

        using var client = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Get, healthUrl)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };

        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"Returned HTTP {(int)response.StatusCode}");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("HTTP/2 health probe failed", exception);
        }
    });

if (migrationMode)
{
    builder.Build().Run();
    return;
}

var dbSetup = builder.AddDotnetProject("db-setup", "../Solace.Db.Setup")
    .WithReference(earthDb)
    .WaitFor(earthDb)
    .WithReference(playfabDb)
    .WaitFor(playfabDb)
    .WithReference(webPortalDb)
    .WaitFor(webPortalDb)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.Restart = "no";
    });

var eventBus = builder.AddDotnetProject("event-bus", "../Solace.EventBus.Server")
    .WithHttpEndpoint(name: "http")
    .WithHealthCheck("event-bus-health-check")
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.Healthcheck = CreateHealthcheck("EventBusServer", isAot: true, useHttp2: true);
    });

builder.Services.AddHealthChecks()
    .AddAsyncCheck("event-bus-health-check", async (cancellationToken) =>
    {
        var endpoint = eventBus.GetEndpoint("http");
        var healthUrl = $"{endpoint.Url}/health";

        using var client = new HttpClient();
        var request = new HttpRequestMessage(HttpMethod.Get, healthUrl)
        {
            Version = HttpVersion.Version20,
            VersionPolicy = HttpVersionPolicy.RequestVersionExact
        };

        try
        {
            var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy($"Returned HTTP {(int)response.StatusCode}");
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("HTTP/2 health probe failed", exception);
        }
    });

var staticDataPath = builder.Configuration["Shared:StaticDataPath"]!;
if (builder.Configuration.GetValue<bool>("Shared:ResolvePaths", false))
{
    staticDataPath = Path.GetFullPath(staticDataPath);
}

var acceptMinecraftEula = builder.AddConfigParameter("Shared:AcceptMinecraftEula");

var buildplateServerSetup = builder.AddDotnetProject("buildplate-server-setup", "../Solace.Buildplate.ServerSetup")
    .WithEnvironmentParameter(acceptMinecraftEula, prefixToRemove: "Shared:")
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.Restart = "no";

        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = false,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
    });

var buildplateLauncherPublicEndpoint = builder.AddConfigParameter("BuildplateLauncher:PublicEndpoint");
var buildplateLauncherMaxPlayers = builder.AddConfigParameter("BuildplateLauncher:MaxPlayers", defaultValue: "100");
var buildplateLauncherMaxActiveInstances = builder.AddConfigParameter("BuildplateLauncher:MaxActiveInstances", defaultValue: "64");

var buildplateLauncher = builder.AddDotnetProject("buildplate-launcher", "../Solace.Buildplate.Launcher")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithReference(buildplateServerSetup)
    .WaitForCompletion(buildplateServerSetup)
    .WithEnvironmentSection(builder.Configuration,
        "BuildplateLauncher",
        prefixToRemove: "BuildplateLauncher:",
        parameterOverrides: [buildplateLauncherPublicEndpoint, buildplateLauncherMaxPlayers, buildplateLauncherMaxActiveInstances])
    .WithEnvironmentParameter(acceptMinecraftEula, prefixToRemove: "Shared:")
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = false,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("BuildplateLauncher", isAot: true, retries: 90, startPeriod: "10s");
    });

var buildplateUpdater = builder.AddDotnetProject("buildplate-updater", "../Solace.Buildplate.Updater")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithReference(buildplateServerSetup)
    .WaitForCompletion(buildplateServerSetup)
    .WithEnvironmentParameter(acceptMinecraftEula, prefixToRemove: "Shared:")
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = false,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("BuildplateUpdater", isAot: true);
    });

var apiPort = builder.Configuration.GetValue<int>("ApiServer:Port", 8089);

var fixUpBuildplatesOnImport = builder.AddConfigParameter("Shared:FixUpBuildplatesOnImport");
var resetDailyLoginStreakOnMissedDay = builder.AddConfigParameter("ApiServer:Challenges:ResetDailyLoginStreakOnMissedDay", defaultValue: "true");
var tappableChallengeDropChance = builder.AddConfigParameter("ApiServer:Challenges:TappableChallengeDropChance", defaultValue: "0.2");

var apiServer = builder.AddDotnetProject("api-server", "../Solace.ApiServer")
    .WithHttpEndpoint(port: apiPort, name: "http")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.TargetHost = "*";
    })
    .WithHttpHealthCheck("/health")
    .WithReference(earthDb)
    .WaitFor(earthDb)
    .WithReference(playfabDb)
    .WaitFor(playfabDb)
    .WaitForCompletion(dbSetup)
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithReference(objectStore)
    .WaitFor(objectStore);

if (!testMode)
{
    apiServer
        .WithReference(buildplateLauncher)
        .WaitFor(buildplateLauncher);
}

apiServer
    .WithEnvironmentSection(builder.Configuration, "ApiServer:Authentication", prefixToRemove: "ApiServer:")
    .WithEnvironmentParameter(resetDailyLoginStreakOnMissedDay, prefixToRemove: "ApiServer:")
    .WithEnvironmentParameter(tappableChallengeDropChance, prefixToRemove: "ApiServer:")
    .WithEnvironmentParameter(fixUpBuildplatesOnImport, prefixToRemove: "Shared:")
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = false,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";

        service.Healthcheck = CreateHealthcheck("ApiServer", isAot: false, retries: 180);
    });

var cdnPort = builder.Configuration.GetValue<int>("Cdn:Port", 8090);

var cdn = builder.AddDotnetProject("cdn", "../Solace.Cdn")
    .WithHttpEndpoint(port: cdnPort, name: "http")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.TargetHost = "*";
    })
    .WithHttpHealthCheck("/health")
    .WithReference(earthDb)
    .WaitFor(earthDb)
    .WaitForCompletion(dbSetup)
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithReference(objectStore)
    .WaitFor(objectStore)
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = true,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("Cdn", isAot: false);
    });

var authServerPort = builder.Configuration.GetValue<int>("AuthServer:Port", 8088);
var webPortalPort = builder.Configuration.GetValue<int>("WebPortal:Port", 5000);

var webPortalPublicEndpoint = builder.AddConfigParameter("Shared:PublicEndpoints:WebPortal", isOptional: true);
var authServerOidcClientSecret = builder.AddConfigParameter("Shared:Oidc:WebPortal:AuthServer:ClientSecret", isSecret: true);
var authServerOidcAllowInsecure = builder.AddConfigParameter("Shared:Oidc:WebPortal:AuthServer:AllowInsecure");
var captchaProvider = builder.AddConfigParameter("Shared:Captcha:Provider", defaultValue: "NoOp");
var captchaCloudflareTurnstileSiteKey = builder.AddConfigParameter("Shared:Captcha:CloudflareTurnstileSiteKey", isOptional: true);
var captchaCloudflareTurnstileSecretKey = builder.AddConfigParameter("Shared:Captcha:CloudflareTurnstileSecretKey", isSecret: true, isOptional: true);
var skinPackEncryptionKey = builder.AddConfigParameter("AuthServer:SkinPackEncryptionKey", defaultValue: "EarthRestoredCustomSkinPackKey01");

// todo: seperate playfab into it's own project
var authServer = builder.AddDotnetProject("auth-server", "../Solace.AuthServer")
    .WithHttpEndpoint(port: authServerPort, name: "http")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.TargetHost = "*";
    })
    .WithHttpHealthCheck("/health")
    .WithReference(earthDb)
    .WaitFor(earthDb)
    .WithReference(playfabDb)
    .WaitFor(playfabDb)
    .WaitForCompletion(dbSetup)
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithEnvironmentSection(builder.Configuration, "AuthServer:Authentication", prefixToRemove: "AuthServer:")
    .WithEnvironmentSection(builder.Configuration, "Shared:Oidc:WebPortal:AuthServer",
        prefixToRemove: "Shared:Oidc:WebPortal:AuthServer:",
        prefixToAdd: "Oidc:",
        authServerOidcClientSecret,
        authServerOidcAllowInsecure)
    .WithEnvironmentParameter(webPortalPublicEndpoint, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(captchaProvider, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(captchaCloudflareTurnstileSiteKey, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(captchaCloudflareTurnstileSecretKey, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(skinPackEncryptionKey, prefixToRemove: "AuthServer:")
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = true,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("Solace.AuthServer", isAot: false);
    });

var locatorPort = builder.Configuration.GetValue<int>("Locator:Port", 8080);

var apiServerPublicEndpoint = builder.AddConfigParameter("Shared:PublicEndpoints:ApiServer", isOptional: true);
var cdnPublicEndpoint = builder.AddConfigParameter("Shared:PublicEndpoints:Cdn", isOptional: true);

var locator = builder.AddDotnetProject("locator", "../Solace.Locator")
    .WithHttpEndpoint(port: locatorPort, name: "http")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.TargetHost = "*";
    })
    .WithHttpHealthCheck("/health")
    .WithReference(apiServer)
    .WaitFor(apiServer)
    .WithReference(cdn)
    .WaitFor(cdn)
    .WithEnvironmentParameter(apiServerPublicEndpoint, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(cdnPublicEndpoint, prefixToRemove: "Shared:")
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.Healthcheck = CreateHealthcheck("Locator", isAot: true);
    });

var tappableGenerator = builder.AddDotnetProject("tappable-generator", "../Solace.TappablesGenerator")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithEnvironment("StaticDataPath", staticDataPath)
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = true,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("TappablesGenerator", isAot: true);
    });

var tileJsonUrl = builder.AddConfigParameter("TileRenderer:TileSource:TileJsonUrl", isOptional: true);
var tileDbConnString = builder.AddConfigParameter("TileRenderer:TileSource:TileDatabaseConnectionString", isOptional: true);

var tileRenderer = builder.AddDotnetProject("tile-renderer", "../Solace.TileRenderer")
    .WithHttpEndpoint(name: "http")
    .WithHttpHealthCheck("/health")
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithEnvironment("StaticDataPath", staticDataPath)
    .WithEnvironmentParameter(tileJsonUrl, prefixToRemove: "TileRenderer:")
    .WithEnvironmentParameter(tileDbConnString, prefixToRemove: "TileRenderer:")
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = true,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";
        service.Healthcheck = CreateHealthcheck("TileRenderer", isAot: true);
    });

var locatorPublicEndpoint = builder.AddConfigParameter("Shared:PublicEndpoints:Locator", isOptional: true);
var authServerPublicEndpoint = builder.AddConfigParameter("Shared:PublicEndpoints:AuthServer", isOptional: true);

var initialAdminPassword = builder.AddConfigParameter("WebPortal:InitialAdminPassword", isSecret: true, isOptional: true);
var adminAccountPassword = builder.AddConfigParameter("WebPortal:AdminAccountPassword", isSecret: true, isOptional: true);

var buildplatePreviewEnabled = builder.AddConfigParameter("WebPortal:BuildplatePreview:Enabled");
var buildplatePreviewGenerationMaxConcurrency = builder.AddConfigParameter("WebPortal:BuildplatePreview:GenerationMaxConcurrency");

var emailProvider = builder.AddConfigParameter("WebPortal:Email:Provider", defaultValue: "NoOp");
var emailFromAddress = builder.AddConfigParameter("WebPortal:Email:FromAddress", isOptional: true);
var emailFromName = builder.AddConfigParameter("WebPortal:Email:FromName", defaultValue: "Solace", isOptional: true);
var emailReplyToAddress = builder.AddConfigParameter("WebPortal:Email:ReplyToAddress", isOptional: true);
var emailSmtpHost = builder.AddConfigParameter("WebPortal:Email:Smtp:Host", isOptional: true);
var emailSmtpPort = builder.AddConfigParameter("WebPortal:Email:Smtp:Port", defaultValue: "587", isOptional: true);
var emailSmtpSecurity = builder.AddConfigParameter("WebPortal:Email:Smtp:Security", defaultValue: "Auto", isOptional: true);
var emailSmtpUsername = builder.AddConfigParameter("WebPortal:Email:Smtp:Username", isOptional: true);
var emailSmtpPassword = builder.AddConfigParameter("WebPortal:Email:Smtp:Password", isSecret: true, isOptional: true);
var emailSmtpEnvelopeFrom = builder.AddConfigParameter("WebPortal:Email:Smtp:EnvelopeFrom", isOptional: true);
var emailSmtpLocalDomain = builder.AddConfigParameter("WebPortal:Email:Smtp:LocalDomain", isOptional: true);
var emailBrevoApiKey = builder.AddConfigParameter("WebPortal:Email:Brevo:ApiKey", isSecret: true, isOptional: true);
var emailResendApiKey = builder.AddConfigParameter("WebPortal:Email:Resend:ApiKey", isSecret: true, isOptional: true);
var emailMailgunApiKey = builder.AddConfigParameter("WebPortal:Email:Mailgun:ApiKey", isSecret: true, isOptional: true);
var emailMailgunDomain = builder.AddConfigParameter("WebPortal:Email:Mailgun:Domain", isOptional: true);
var emailMailgunRegion = builder.AddConfigParameter("WebPortal:Email:Mailgun:Region", defaultValue: "US", isOptional: true);
var emailPostmarkServerToken = builder.AddConfigParameter("WebPortal:Email:Postmark:ServerToken", isSecret: true, isOptional: true);
var emailPostmarkMessageStream = builder.AddConfigParameter("WebPortal:Email:Postmark:MessageStream", defaultValue: "outbound", isOptional: true);
var emailSendGridApiKey = builder.AddConfigParameter("WebPortal:Email:SendGrid:ApiKey", isSecret: true, isOptional: true);

var webportalOidcSigningCertPassword = builder.AddConfigParameter("Shared:Oidc:WebPortal:SigningCertPassword", isSecret: true, isOptional: true);
var webportalOidcEncryptionCertPassword = builder.AddConfigParameter("Shared:Oidc:WebPortal:EncryptionCertPassword", isSecret: true, isOptional: true);

var webPortal = builder.AddDotnetProject("web-portal", "../Solace.WebPortal")
    .WithHttpEndpoint(port: webPortalPort, name: "http")
    .WithEndpoint("http", endpoint =>
    {
        endpoint.TargetHost = "*";
    })
    .WithHttpHealthCheck("/health")
    .WithReference(authServer)
    .WaitFor(authServer)
    .WithReference(earthDb)
    .WaitFor(earthDb)
    .WithReference(playfabDb)
    .WaitFor(playfabDb)
    .WithReference(webPortalDb)
    .WaitFor(webPortalDb)
    .WaitForCompletion(dbSetup)
    .WithReference(eventBus)
    .WaitFor(eventBus)
    .WithReference(objectStore)
    .WaitFor(objectStore)
    .WithEnvironment("PORT_SELF", webPortalPort.ToString(CultureInfo.InvariantCulture))
    .WithEnvironment("StaticDataPath", staticDataPath)
    .WithEnvironmentSection(builder.Configuration, "Shared:Oidc:WebPortal",
        prefixToRemove: "Shared:Oidc:WebPortal:",
        prefixToAdd: "Oidc:",
        authServerOidcClientSecret,
        authServerOidcAllowInsecure,
        webportalOidcSigningCertPassword,
        webportalOidcEncryptionCertPassword)
    .WithEnvironmentParameter(captchaProvider, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(captchaCloudflareTurnstileSiteKey, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(captchaCloudflareTurnstileSecretKey, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(webPortalPublicEndpoint, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(locatorPublicEndpoint, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(authServerPublicEndpoint, prefixToRemove: "Shared:")
    .WithEnvironmentParameter(initialAdminPassword, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(adminAccountPassword, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(buildplatePreviewEnabled, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(buildplatePreviewGenerationMaxConcurrency, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailProvider, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailFromAddress, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailFromName, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailReplyToAddress, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpHost, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpPort, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpSecurity, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpUsername, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpPassword, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpEnvelopeFrom, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSmtpLocalDomain, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailBrevoApiKey, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailResendApiKey, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailMailgunApiKey, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailMailgunDomain, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailMailgunRegion, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailPostmarkServerToken, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailPostmarkMessageStream, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(emailSendGridApiKey, prefixToRemove: "WebPortal:")
    .WithEnvironmentParameter(fixUpBuildplatesOnImport, prefixToRemove: "Shared:")
    .PublishAsDockerComposeService((resource, service) =>
    {
        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "static-data-volume",
            Type = "bind",
            Source = staticDataPath,
            Target = "/app/static-data",
            ReadOnly = true,
        });

        service.Environment["StaticDataPath"] = "/app/static-data";

        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "oidc-signing-cert-volume",
            Type = "bind",
            Source = builder.Configuration["Shared:Oidc:WebPortal:SigningCertPath"],
            Target = "/app/certs/oidc-signing-cert.pfx",
            ReadOnly = true,
        });

        service.Environment["Oidc__SigningCertPath"] = "/app/certs/oidc-signing-cert.pfx";

        service.AddVolume(new Aspire.Hosting.Docker.Resources.ServiceNodes.Volume
        {
            Name = "oidc-encryption-cert-volume",
            Type = "bind",
            Source = builder.Configuration["Shared:Oidc:WebPortal:EncryptionCertPath"],
            Target = "/app/certs/oidc-encryption-cert.pfx",
            ReadOnly = true,
        });

        service.Environment["Oidc__EncryptionCertPath"] = "/app/certs/oidc-encryption-cert.pfx";

        service.ExtraHosts["host.docker.internal"] = "host-gateway";

        service.Healthcheck = CreateHealthcheck("Solace.WebPortal", isAot: false);
    });

authServer.WithReference(webPortal);

if (useFakeTime)
{
    apiServer.WithEnvironment("Testing__UseFakeTime", "true");
    authServer.WithEnvironment("Testing__UseFakeTime", "true");
    webPortal.WithEnvironment("Testing__UseFakeTime", "true");
    tappableGenerator.WithEnvironment("Testing__UseFakeTime", "true");
    eventBus.WithEnvironment("Testing__UseFakeTime", "true");
}

builder.AddContainer("caddy", "caddy", "2-alpine")
    .WithExternalHttpEndpoints()
    .WaitFor(webPortal)
    .WaitFor(locator)
    .WaitFor(authServer)
    .WaitFor(apiServer)
    .WaitFor(cdn)
    .WithBindMount("./Caddyfile", "/etc/caddy/Caddyfile", isReadOnly: true)
    .WithBindMount("./certs", "/etc/caddy/certs", isReadOnly: true)
    .WithVolume("caddy-data", "/data")
    .WithVolume("caddy-config", "/config")
    .WithLifetime(ContainerLifetime.Persistent);

var app = builder.Build();

await app.RunAsync();

static Aspire.Hosting.Docker.Resources.ServiceNodes.Healthcheck CreateHealthcheck(string executableName, bool isAot, bool useHttp2 = false, int retries = 30, string startPeriod = "5s")
{
    List<string> test = isAot
        ? ["CMD", $"./{executableName}", "--healthcheck"]
        : ["CMD", "dotnet", $"{executableName}.dll", "--healthcheck"];

    if (useHttp2)
    {
        test.Add("--http2");
    }

    return new Aspire.Hosting.Docker.Resources.ServiceNodes.Healthcheck
    {
        Test = test,
        Interval = "2s",
        Timeout = "5s",
        Retries = retries,
        StartPeriod = startPeriod,
    };
}
