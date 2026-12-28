using System.Net;

namespace Solace.Host.AllInOne.Tests;

public sealed class SolaceAllInOneOptionsTests
{
    [Test]
    public async Task GetBindIPAddress_ValidAndInvalidAddresses()
    {
        var opts = new SolaceAllInOneOptions { BindAddress = "127.0.0.1" };
        await Assert.That(opts.GetBindIPAddress()).IsEqualTo(IPAddress.Loopback);

        opts.BindAddress = "0.0.0.0";
        await Assert.That(opts.GetBindIPAddress()).IsEqualTo(IPAddress.Any);

        opts.BindAddress = "not-an-ip";
        await Assert.That(opts.GetBindIPAddress()).IsEqualTo(IPAddress.Any);
    }

    [Test]
    public async Task BuildConnectionString_FormatsExpectedNpgsqlString()
    {
        var opts = new SolaceAllInOneOptions
        {
            PostgresHost = "db.local",
            PostgresPort = 5433,
            PostgresUsername = "solace",
            PostgresPassword = "secret",
        };

        var conn = opts.BuildConnectionString("EarthDb");
        await Assert.That(conn).IsEqualTo("Host=db.local;Port=5433;Username=solace;Password=secret;Database=EarthDb");
    }

    [Test]
    public async Task PublicUrlHelpers_UseDefaultsAndRespectOverrides()
    {
        var opts = new SolaceAllInOneOptions
        {
            PublicHost = "192.168.1.50",
            WebPortalPort = 5000,
            LocatorPort = 8080,
            AuthServerPort = 8088,
            ApiServerPort = 8089,
            CdnPort = 8090,
        };

        await Assert.That(opts.GetPublicWebPortalUrl()).IsEqualTo("http://192.168.1.50:5000");
        await Assert.That(opts.GetPublicLocatorUrl()).IsEqualTo("http://192.168.1.50:8080");
        await Assert.That(opts.GetPublicAuthServerUrl()).IsEqualTo("http://192.168.1.50:8088");
        await Assert.That(opts.GetPublicApiServerUrl()).IsEqualTo("http://192.168.1.50:8089");
        await Assert.That(opts.GetPublicCdnUrl()).IsEqualTo("http://192.168.1.50:8090");
        await Assert.That(opts.GetBuildplatePublicHost()).IsEqualTo("192.168.1.50");

        opts.WebPortalPublicEndpoint = "https://portal.example.com";
        opts.LocatorPublicEndpoint = "https://locator.example.com";
        opts.AuthServerPublicEndpoint = "https://auth.example.com";
        opts.ApiServerPublicEndpoint = "https://api.example.com";
        opts.CdnPublicEndpoint = "https://cdn.example.com";
        opts.BuildplatePublicEndpoint = "play.example.com";

        await Assert.That(opts.GetPublicWebPortalUrl()).IsEqualTo("https://portal.example.com");
        await Assert.That(opts.GetPublicLocatorUrl()).IsEqualTo("https://locator.example.com");
        await Assert.That(opts.GetPublicAuthServerUrl()).IsEqualTo("https://auth.example.com");
        await Assert.That(opts.GetPublicApiServerUrl()).IsEqualTo("https://api.example.com");
        await Assert.That(opts.GetPublicCdnUrl()).IsEqualTo("https://cdn.example.com");
        await Assert.That(opts.GetBuildplatePublicHost()).IsEqualTo("play.example.com");
    }
}
