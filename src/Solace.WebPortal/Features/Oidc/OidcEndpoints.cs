using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using Solace.WebPortal.Common;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Oidc;

public static class OidcEndpoints
{
    public static void MapOidcEndpoints(this WebApplication app)
    {
        app.MapGet("/connect/authorize", async (HttpContext context, SignInManager<ApplicationUser> signInManager, IOpenIddictApplicationManager applicationManager, IOptions<IdentityOptions> identityOptions) =>
        {
            var request = context.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("Invalid OIDC request.");

            var result = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
            if (!result.Succeeded)
            {
                return Results.Challenge(new AuthenticationProperties
                {
                    RedirectUri = context.Request.PathBase + context.Request.Path + QueryString.Create(context.Request.Query.ToList())
                }, [IdentityConstants.ApplicationScheme]);
            }

            if (string.IsNullOrEmpty(request.ClientId))
            {
                return CreateOidcForbid(OpenIddictConstants.Errors.InvalidClient, "The client identifier is missing.");
            }

            var application = await applicationManager.FindByClientIdAsync(request.ClientId, context.RequestAborted);
            if (application is null)
            {
                return CreateOidcForbid(OpenIddictConstants.Errors.InvalidClient, "The client application cannot be found.");
            }

            var consentType = await applicationManager.GetConsentTypeAsync(application, context.RequestAborted);
            if (!string.Equals(consentType, OpenIddictConstants.ConsentTypes.Implicit, StringComparison.Ordinal))
            {
                return CreateOidcForbid(OpenIddictConstants.Errors.ConsentRequired, "Explicit user consent is required for this client.");
            }

            var user = await signInManager.UserManager.GetUserAsync(result.Principal);
            if (user is null)
            {
                return Results.Challenge(new AuthenticationProperties
                {
                    RedirectUri = context.Request.PathBase + context.Request.Path + QueryString.Create(context.Request.Query.ToList())
                }, [IdentityConstants.ApplicationScheme]);
            }

            if (!await CanUserSignInAsync(signInManager, user))
            {
                return CreateOidcForbid(OpenIddictConstants.Errors.AccessDenied, "The user is no longer allowed to sign in.");
            }

            var principal = await BuildOidcPrincipalAsync(
                signInManager,
                user,
                request.GetScopes(),
                resources: null,
                identityOptions.Value.ClaimsIdentity.SecurityStampClaimType);

            return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        });

        app.MapPost("/connect/token", async (
            HttpContext context,
            SignInManager<ApplicationUser> signInManager,
            IOptions<IdentityOptions> identityOptions) =>
        {
            var request = context.GetOpenIddictServerRequest();
            if (request is not null && (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType()))
            {
                var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
                if (!result.Succeeded || result.Principal is null)
                {
                    return CreateOidcForbid(OpenIddictConstants.Errors.InvalidGrant, "The token is no longer valid.");
                }

                var userId = result.Principal.GetClaim(OpenIddictConstants.Claims.Subject)
                    ?? result.Principal.FindFirstValue(ClaimTypes.NameIdentifier);
                if (string.IsNullOrEmpty(userId))
                {
                    return CreateOidcForbid(OpenIddictConstants.Errors.InvalidGrant, "The token is no longer valid.");
                }

                var user = await signInManager.UserManager.FindByIdAsync(userId);
                if (user is null)
                {
                    return CreateOidcForbid(OpenIddictConstants.Errors.InvalidGrant, "The token is no longer valid.");
                }

                if (!await CanUserSignInAsync(signInManager, user))
                {
                    return CreateOidcForbid(OpenIddictConstants.Errors.InvalidGrant, "The user is no longer allowed to sign in.");
                }

                var securityStampClaimType = identityOptions.Value.ClaimsIdentity.SecurityStampClaimType;
                if (signInManager.UserManager.SupportsUserSecurityStamp)
                {
                    var tokenStamp = result.Principal.FindFirstValue(securityStampClaimType);
                    var currentStamp = await signInManager.UserManager.GetSecurityStampAsync(user);
                    if (string.IsNullOrEmpty(tokenStamp) || !string.Equals(tokenStamp, currentStamp, StringComparison.Ordinal))
                    {
                        return CreateOidcForbid(OpenIddictConstants.Errors.InvalidGrant, "The token is no longer valid.");
                    }
                }

                var principal = await BuildOidcPrincipalAsync(
                    signInManager,
                    user,
                    result.Principal.GetScopes(),
                    result.Principal.GetResources(),
                    securityStampClaimType);

                return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
            }

            return CreateOidcForbid(OpenIddictConstants.Errors.UnsupportedGrantType, "The specified grant type is not supported.");
        });

        app.MapMethods("/connect/userinfo", ["GET", "POST"], async (HttpContext context, UserManager<ApplicationUser> userManager, IUserClaimsPrincipalFactory<ApplicationUser> principalFactory) =>
        {
            var result = await context.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);

            if (result.Principal is null)
            {
                return Results.Challenge(properties: null, [OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme]);
            }

            var userId = result.Principal.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? result.Principal.FindFirst(OpenIddictConstants.Claims.Subject)?.Value;

            if (string.IsNullOrEmpty(userId))
            {
                return Results.Challenge(properties: null, [OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme]);
            }

            var user = await userManager.FindByIdAsync(userId);
            if (user is null || (userManager.SupportsUserLockout && await userManager.IsLockedOutAsync(user)))
            {
                return Results.Challenge(properties: null, [OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme]);
            }

            var claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                [OpenIddictConstants.Claims.Subject] = userId
            };

            if (result.Principal.HasScope(OpenIddictConstants.Scopes.Email))
            {
                var email = await userManager.GetEmailAsync(user);
                if (!string.IsNullOrEmpty(email))
                {
                    claims[OpenIddictConstants.Claims.Email] = email;
                }
            }

            if (result.Principal.HasScope(OpenIddictConstants.Scopes.Profile))
            {
                var fullDbPrincipal = await principalFactory.CreateAsync(user);

                claims["can_create_profile"] = fullDbPrincipal.HasPermission(Permissions.CreateProfile) ? "true" : "false";
            }

            return Results.Ok(claims);
        });

        app.MapGet("/connect/logout", async (HttpContext context) =>
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Results.SignOut(properties: new AuthenticationProperties { RedirectUri = "/" }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        });
    }

    internal static async Task<bool> CanUserSignInAsync(SignInManager<ApplicationUser> signInManager, ApplicationUser user)
    {
        if (!await signInManager.CanSignInAsync(user))
        {
            return false;
        }

        if (signInManager.UserManager.SupportsUserLockout && await signInManager.UserManager.IsLockedOutAsync(user))
        {
            return false;
        }

        return true;
    }

    internal static async Task<ClaimsPrincipal> BuildOidcPrincipalAsync(SignInManager<ApplicationUser> signInManager, ApplicationUser user, IEnumerable<string> scopes, IEnumerable<string>? resources, string securityStampClaimType)
    {
        var principal = await signInManager.CreateUserPrincipalAsync(user);
        var identity = (ClaimsIdentity)principal.Identity!;

        if (!identity.HasClaim(claim => claim.Type == OpenIddictConstants.Claims.Subject))
        {
            var userId = await signInManager.UserManager.GetUserIdAsync(user);
            identity.AddClaim(new Claim(OpenIddictConstants.Claims.Subject, userId));
        }

        principal.SetScopes(scopes);
        if (resources is not null)
        {
            principal.SetResources(resources);
        }

        ApplyClaimDestinations(principal, securityStampClaimType);
        return principal;
    }

    internal static void ApplyClaimDestinations(ClaimsPrincipal principal, string securityStampClaimType)
    {
        foreach (var claim in principal.Claims)
        {
            if (string.Equals(claim.Type, securityStampClaimType, StringComparison.Ordinal))
            {
                claim.SetDestinations([]);
                continue;
            }

            var destinations = new List<string> { OpenIddictConstants.Destinations.AccessToken };

            if (claim.Type is ClaimTypes.NameIdentifier or OpenIddictConstants.Claims.Subject or ClaimTypes.Email or OpenIddictConstants.Claims.Email)
            {
                destinations.Add(OpenIddictConstants.Destinations.IdentityToken);
            }

            claim.SetDestinations(destinations);
        }
    }

    private static IResult CreateOidcForbid(string error, string description)
        => Results.Forbid(
            properties: new AuthenticationProperties(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
            }),
            authenticationSchemes: [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
