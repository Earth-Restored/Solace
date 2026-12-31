using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.Db.Tests;

namespace Solace.Host.AllInOne.Tests;

public sealed class SolaceAllInOneHostSmokeTests
{
    private static int[] GetDistinctFreeTcpPorts(int count)
    {
        // Pick ports outside the OS ephemeral port range (Linux default 32768-60999,
        // Windows/macOS 49152-65535) so outbound TCP connections or other parallel
        // test processes using bind(0) cannot steal them while services start up.
        const int minPort = 20000;
        const int maxPort = 32000;

        var listeners = new List<TcpListener>(count);
        var ports = new int[count];
        try
        {
            var attempts = 0;
            while (listeners.Count < count && attempts++ < 500)
            {
                var candidate = Random.Shared.Next(minPort, maxPort);
                var listener = new TcpListener(IPAddress.Loopback, candidate);
                try
                {
                    listener.Start();
                    ports[listeners.Count] = ((IPEndPoint)listener.LocalEndpoint).Port;
                    listeners.Add(listener);
                }
                catch (SocketException)
                {
                    listener.Dispose();
                }
            }

            while (listeners.Count < count)
            {
                var listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                ports[listeners.Count] = ((IPEndPoint)listener.LocalEndpoint).Port;
                listeners.Add(listener);
            }

            return ports;
        }
        finally
        {
            foreach (var listener in listeners)
            {
                listener.Dispose();
            }
        }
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

        var ports = GetDistinctFreeTcpPorts(7);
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
            EventBusPort = ports[0],
            ObjectStorePort = ports[1],
            WebPortalPort = ports[2],
            LocatorPort = ports[3],
            AuthServerPort = ports[4],
            ApiServerPort = ports[5],
            CdnPort = ports[6],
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
