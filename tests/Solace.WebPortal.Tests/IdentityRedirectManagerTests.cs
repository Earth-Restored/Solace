using Solace.WebPortal.Components.Account;

namespace Solace.WebPortal.Tests;

public sealed class IdentityRedirectManagerTests
{
    private const string BaseUri = "https://portal.example.com/";

    private static string FakeToBaseRelativePath(string uri)
    {
        if (uri.StartsWith(BaseUri, StringComparison.OrdinalIgnoreCase))
        {
            return uri[BaseUri.Length..];
        }

        throw new ArgumentException($"The URI '{uri}' is not contained by the base URI '{BaseUri}'.", nameof(uri));
    }

    [Test]
    public async Task SanitizeLocalRedirectUri_AllowsValidLocalAndSameOriginUris()
    {
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("/Account/Manage", FakeToBaseRelativePath))
            .IsEqualTo("/Account/Manage");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("Account/Lockout", FakeToBaseRelativePath))
            .IsEqualTo("Account/Lockout");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("/connect/authorize?client_id=test&redirect_uri=https%3A%2F%2Fauth.example.com", FakeToBaseRelativePath))
            .IsEqualTo("/connect/authorize?client_id=test&redirect_uri=https%3A%2F%2Fauth.example.com");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("https://portal.example.com/Account/Manage?tab=1", FakeToBaseRelativePath))
            .IsEqualTo("Account/Manage?tab=1");
    }

    [Test]
    public async Task SanitizeLocalRedirectUri_RejectsOpenRedirectsAndExternalUrls()
    {
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri(null, FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("//attacker.example", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("///attacker.example/login", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("/\\attacker.example", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("\\attacker.example", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri(" //attacker.example", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("https://attacker.example/phish", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("javascript:alert(1)", FakeToBaseRelativePath)).IsEqualTo("/");
        await Assert.That(IdentityRedirectManager.SanitizeLocalRedirectUri("/Account/Manage\r\nLocation: https://attacker.example", FakeToBaseRelativePath)).IsEqualTo("/");
    }
}
