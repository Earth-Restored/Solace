using Microsoft.AspNetCore.Http;
using Solace.WebPortal.SecurityHeaders;

namespace Solace.WebPortal.Tests;

public sealed class SecurityHeadersTests
{
    [Test]
    public async Task Apply_SetsBaselineSecurityHeaders()
    {
        var headers = new HeaderDictionary();
        var csp = SecurityHeadersMiddleware.BuildContentSecurityPolicy("https://auth.example.com/some/path", isDevelopment: false);
        SecurityHeadersMiddleware.Apply(headers, csp);

        await Assert.That(headers["X-Content-Type-Options"].ToString()).IsEqualTo("nosniff");
        await Assert.That(headers["X-Frame-Options"].ToString()).IsEqualTo("DENY");
        await Assert.That(headers["Referrer-Policy"].ToString()).IsEqualTo("strict-origin-when-cross-origin");
        await Assert.That(headers["Permissions-Policy"].ToString()).IsEqualTo("camera=(), microphone=(), geolocation=()");

        var appliedCsp = headers["Content-Security-Policy"].ToString();
        await Assert.That(appliedCsp).Contains("default-src 'self'");
        await Assert.That(appliedCsp).Contains("frame-ancestors 'none'");
        await Assert.That(appliedCsp).Contains("object-src 'none'");
        await Assert.That(appliedCsp).Contains("form-action 'self' https://auth.example.com;");
        await Assert.That(appliedCsp).Contains("https://unpkg.com");
        await Assert.That(appliedCsp).DoesNotContain("cdn.jsdelivr.net");
        await Assert.That(appliedCsp).DoesNotContain("upgrade-insecure-requests");
    }

    [Test]
    public async Task BuildContentSecurityPolicy_AllowsDevSocketsOnlyInDevelopment()
    {
        var prodCsp = SecurityHeadersMiddleware.BuildContentSecurityPolicy(null, isDevelopment: false);
        var devCsp = SecurityHeadersMiddleware.BuildContentSecurityPolicy(null, isDevelopment: true);

        await Assert.That(prodCsp).DoesNotContain("ws:");
        await Assert.That(devCsp).Contains("ws: wss:");
    }
}
