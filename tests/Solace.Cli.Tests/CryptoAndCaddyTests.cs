using System.Security.Cryptography.X509Certificates;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class CryptoAndCaddyTests
{
    [Test]
    public async Task CryptoHelper_PasswordValidationAndGeneration()
    {
        await Assert.That(CryptoHelper.ValidateIdentityPassword("Ab1!")).IsNotNull();
        await Assert.That(CryptoHelper.ValidateIdentityPassword("abcdef1!")).IsNotNull();
        await Assert.That(CryptoHelper.ValidateIdentityPassword("ABCDEF1!")).IsNotNull();
        await Assert.That(CryptoHelper.ValidateIdentityPassword("Abcdef!!")).IsNotNull();
        await Assert.That(CryptoHelper.ValidateIdentityPassword("Abcdef12")).IsNotNull();
        await Assert.That(CryptoHelper.ValidateIdentityPassword("Abcdef1!")).IsNull();

        for (var i = 0; i < 10; i++)
        {
            var generated = CryptoHelper.GenerateIdentityPassword(20);
            await Assert.That(generated.Length).IsEqualTo(20);
            await Assert.That(CryptoHelper.ValidateIdentityPassword(generated)).IsNull();
        }

        await Assert.That(CryptoHelper.GenerateAlphanumericPassword(16).Length).IsEqualTo(16);
        await Assert.That(CryptoHelper.GenerateRandomHex(16).Length).IsEqualTo(32);
    }

    [Test]
    public async Task CryptoHelper_GenerateSelfSignedCert_ProducesLoadablePfx()
    {
        var path = Path.Combine(Path.GetTempPath(), $"solace-cert-{Guid.NewGuid():N}.pfx");
        try
        {
            CryptoHelper.GenerateSelfSignedCert("solace.local", path, "pass123");
            using var cert = X509CertificateLoader.LoadPkcs12FromFile(path, "pass123");
            await Assert.That(cert.Subject).Contains("CN=solace.local");
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Test]
    public async Task CaddyConfigGenerator_GeneratesCaddyfileAndComposeOverride()
    {
        var endpoints = new List<EndpointConfig>
        {
            new("web-portal", "WEB_PORTAL", "", 8080) { Subdomain = "" },
            new("api-server", "API_SERVER", "api", 8081) { Subdomain = "api" },
            new("buildplate-launcher", "BP", "bp", 19132) { Subdomain = "bp" },
        };

        var httpSub = CaddyConfigGenerator.GenerateCaddyfile(endpoints, "example.com", HttpsMode.None, useSubdomains: true, null, null);
        await Assert.That(httpSub).Contains("auto_https off");
        await Assert.That(httpSub).Contains("http://example.com {");
        await Assert.That(httpSub).Contains("http://api.example.com {");
        await Assert.That(httpSub).DoesNotContain("buildplate-launcher");

        var custom = CaddyConfigGenerator.GenerateCaddyfile(endpoints, "example.com", HttpsMode.CustomCertificate, useSubdomains: false, "cert.pem", "key.pem");
        await Assert.That(custom).Contains("tls /etc/caddy/certs/cert.pem /etc/caddy/certs/key.pem");
        await Assert.That(custom).Contains(":8080 {");
        await Assert.That(custom).Contains("import tls_config");

        Action missingCert = () => CaddyConfigGenerator.GenerateCaddyfile(endpoints, "example.com", HttpsMode.CustomCertificate, true, null, "key.pem");
        await Assert.That(missingCert).Throws<InvalidOperationException>();

        var overrideYaml = CaddyConfigGenerator.GenerateSolaceComposeOverride(endpoints, HttpsMode.AutomaticLetsEncrypt, useSubdomains: true, baseBuildplatePort: 19132, buildplatePortCount: 4);
        await Assert.That(overrideYaml).Contains("\"80:80\"");
        await Assert.That(overrideYaml).Contains("\"443:443\"");
        await Assert.That(overrideYaml).Contains("\"19132-19135:19132-19135/udp\"");
    }

    [Test]
    public async Task ProgressReadStream_ReportsBytesAndRejectsWrites()
    {
        var deltas = new List<long>();
        using var inner = new MemoryStream(new byte[8]);
        using var stream = new ProgressReadStream(inner, read => deltas.Add(read));

        var buf = new byte[3];
        await Assert.That(stream.Read(buf, 0, 3)).IsEqualTo(3);
        await Assert.That(await stream.ReadAsync(buf.AsMemory(0, 3))).IsEqualTo(3);
        await Assert.That(stream.Read(buf.AsSpan(0, 3))).IsEqualTo(2);
        await Assert.That(deltas).IsEquivalentTo([3L, 3L, 2L]);
        await Assert.That(() => stream.Write(buf, 0, 1)).Throws<NotSupportedException>();
        await Assert.That(() => stream.SetLength(0)).Throws<NotSupportedException>();
    }
}
