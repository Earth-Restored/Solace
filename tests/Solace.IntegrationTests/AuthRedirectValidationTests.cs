using Solace.AuthServer;

namespace Solace.IntegrationTests;

public sealed class AuthRedirectValidationTests
{
    [Test]
    public async Task SanitizeLocalReturnUrl_AllowsValidLocalPathsAndRejectsOpenRedirects()
    {
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("/login.live.com/ppsecure/InlineConnect.srf"))
            .IsEqualTo("/login.live.com/ppsecure/InlineConnect.srf");
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("/login.live.com/ppsecure/oauth20_authorize.srf?redirect_uri=ms-xal-123%3A%2F%2Fauth&state=abc"))
            .IsEqualTo("/login.live.com/ppsecure/oauth20_authorize.srf?redirect_uri=ms-xal-123%3A%2F%2Fauth&state=abc");

        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl(null)).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("https://evil.example/phish")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("//evil.example/phish")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("/\\evil.example/phish")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("javascript:alert(1)")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
        await Assert.That(AuthRedirectValidation.SanitizeLocalReturnUrl("/path\r\nLocation: https://evil.example")).IsEqualTo(AuthRedirectValidation.DefaultReturnUrl);
    }
}
