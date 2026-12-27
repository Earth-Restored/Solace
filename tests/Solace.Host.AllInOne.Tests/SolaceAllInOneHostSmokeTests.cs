using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Db.Tests;

namespace Solace.Host.AllInOne.Tests;

public sealed class SolaceAllInOneHostSmokeTests
{
    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FindRepoStaticDataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "staticdata");
            if (Directory.Exists(Path.Combine(candidate, "catalog")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository staticdata directory.");
    }

    [Test]
    public async Task SolaceAllInOneHost_StartsServesHttpEndpointsAndShutsDownCleanly(CancellationToken cancellationToken)
    {
        var pg = await PostgresTestContainer.GetSharedAsync();
        var earthDb = await pg.CreateDatabaseAsync("aio_earth");
        var playfabDb = await pg.CreateDatabaseAsync("aio_playfab");
        var webDb = await pg.CreateDatabaseAsync("aio_web");

        var dataDir = Path.Combine(Path.GetTempPath(), $"solace-aio-smoke-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDir);

        var options = new SolaceAllInOneOptions
        {
            EnvironmentName = "Production",
            PostgresHost = PostgresTestContainer.Host,
            PostgresPort = pg.Port,
            PostgresUsername = PostgresTestContainer.Username,
            PostgresPassword = PostgresTestContainer.Password,
            EarthDbName = earthDb,
            PlayfabDbName = playfabDb,
            WebPortalDbName = webDb,
            StaticDataPath = FindRepoStaticDataDir(),
            DataDirectory = dataDir,
            BindAddress = "127.0.0.1",
            PublicHost = "127.0.0.1",
            EventBusPort = GetFreeTcpPort(),
            ObjectStorePort = GetFreeTcpPort(),
            WebPortalPort = GetFreeTcpPort(),
            LocatorPort = GetFreeTcpPort(),
            AuthServerPort = GetFreeTcpPort(),
            ApiServerPort = GetFreeTcpPort(),
            CdnPort = GetFreeTcpPort(),
            EnableBuildplates = false,
            EnableBuildplateUpdater = false,
            DisableOpenTelemetry = true,
        };

        try
        {
            await using var host = new SolaceAllInOneHost(options, NullLoggerFactory.Instance);
            await host.StartAsync(cancellationToken);

            await Assert.That(host.IsRunning).IsTrue();

            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

            using var locatorResp = await http.GetAsync($"{options.GetPublicLocatorUrl()}/api/v1.1/player/environment", cancellationToken);
            await Assert.That(locatorResp.StatusCode).IsEqualTo(HttpStatusCode.OK);

            using var aboutResp = await http.GetAsync($"{options.GetPublicWebPortalUrl()}/api/about/info", cancellationToken);
            await Assert.That(aboutResp.StatusCode).IsEqualTo(HttpStatusCode.OK);

            using var cdnResp = await http.GetAsync($"{options.GetPublicCdnUrl()}/tile/0/0/1_1_15.png", cancellationToken);
            await Assert.That(cdnResp.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);

            await host.DisposeAsync();
            await Assert.That(host.IsRunning).IsFalse();
        }
        finally
        {
            try
            {
                Directory.Delete(dataDir, recursive: true);
            }
            catch
            {
            }
        }
    }
}
