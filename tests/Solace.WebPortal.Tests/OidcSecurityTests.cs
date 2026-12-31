using System.Security.Claims;
using OpenIddict.Abstractions;
using Solace.WebPortal.Features.Oidc;

namespace Solace.WebPortal.Tests;

public sealed class OidcSecurityTests
{
    [Test]
    public async Task ApplyClaimDestinations_ExcludesSecurityStampFromAccessAndIdentityTokens()
    {
        const string securityStampType = "AspNet.Identity.SecurityStamp";
        var identity = new ClaimsIdentity(
        [
            new Claim(OpenIddictConstants.Claims.Subject, "42"),
            new Claim(ClaimTypes.Email, "player@example.com"),
            new Claim("Permission", "CreateProfile"),
            new Claim(securityStampType, "secret-stamp-value"),
        ], "Identity.Application");

        var principal = new ClaimsPrincipal(identity);
        OidcEndpoints.ApplyClaimDestinations(principal, securityStampType);

        var stampClaim = principal.FindFirst(securityStampType)!;
        await Assert.That(stampClaim.GetDestinations().IsEmpty).IsTrue();

        var subjectClaim = principal.FindFirst(OpenIddictConstants.Claims.Subject)!;
        await Assert.That(subjectClaim.GetDestinations()).Contains(OpenIddictConstants.Destinations.AccessToken);
        await Assert.That(subjectClaim.GetDestinations()).Contains(OpenIddictConstants.Destinations.IdentityToken);

        var emailClaim = principal.FindFirst(ClaimTypes.Email)!;
        await Assert.That(emailClaim.GetDestinations()).Contains(OpenIddictConstants.Destinations.AccessToken);
        await Assert.That(emailClaim.GetDestinations()).Contains(OpenIddictConstants.Destinations.IdentityToken);

        var permissionClaim = principal.FindFirst("Permission")!;
        await Assert.That(permissionClaim.GetDestinations()).Contains(OpenIddictConstants.Destinations.AccessToken);
        await Assert.That(permissionClaim.GetDestinations()).DoesNotContain(OpenIddictConstants.Destinations.IdentityToken);
    }
}
