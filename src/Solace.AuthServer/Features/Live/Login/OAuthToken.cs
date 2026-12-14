using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Solace.AuthServer.Features.Common;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.Live.Login;

// The code (from the login page) and refresh token are Live user tokens, the access token is the Xbox ticket
public sealed class OAuthToken
{
    private sealed record OAuthTokenResponse(
        [property: JsonPropertyName("token_type")] string TokenType,
        [property: JsonPropertyName("expires_in")] long ExpiresIn,
        [property: JsonPropertyName("scope")] string Scope,
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("refresh_token")] string RefreshToken,
        [property: JsonPropertyName("user_id")] string UserId
    );

    public static void MapEndpoint(IEndpointRouteBuilder app)
        => app.MapPost("login.live.com/oauth20_token.srf", HandleAsync)
            .DisableAntiforgery()
            .Accepts<string>("application/x-www-form-urlencoded");

    private static async Task<Results<ContentHttpResult, BadRequest<string>>> HandleAsync(
        HttpContext httpContext,
        [FromServices] EarthDbContext earthDb,
        [FromServices] CryptoSecrets cryptoSecrets,
        [FromServices] IOptions<AuthSettings> authSettingsOption,
        [FromServices] TimeProvider timeProvider,
        ILogger<OAuthToken> logger,
        CancellationToken cancellationToken)
    {
        if (!httpContext.Request.HasFormContentType)
        {
            return TypedResults.BadRequest("invalid_request");
        }

        var form = await httpContext.Request.ReadFormAsync(cancellationToken);
        var grantType = form["grant_type"].ToString();
        var code = form["code"].ToString();
        var refreshToken = form["refresh_token"].ToString();
        var scope = form.TryGetValue("scope", out var scopeValues) && !string.IsNullOrEmpty(scopeValues.ToString())
            ? scopeValues.ToString()
            : null;

        var userTokenString = grantType switch
        {
            "authorization_code" => code,
            "refresh_token" => refreshToken,
            _ => null,
        };

        if (string.IsNullOrEmpty(userTokenString))
        {
            return TypedResults.BadRequest("invalid_request");
        }

        var userToken = JwtUtils.Verify<UserToken>(userTokenString, cryptoSecrets.LoginUserTokenSecret, logger, timeProvider);
        if (userToken is null)
        {
            return TypedResults.BadRequest("invalid_grant");
        }

        var profile = await earthDb.Profiles
            .AsNoTracking()
            .FirstOrDefaultAsync(profile => profile.Id == userToken.Data.ProfileId, cancellationToken);

        if (profile is null || string.IsNullOrEmpty(profile.Username))
        {
            return TypedResults.BadRequest("invalid_grant");
        }

        var authSettings = authSettingsOption.Value;

        var nextUserTokenValidity = ValidityDatePair.Create(authSettings.UserTokenValidityMinutes, timeProvider);
        var nextUserToken = new UserToken(profile.Id, profile.Username);
        var nextUserTokenString = JwtUtils.Sign(nextUserToken, cryptoSecrets.LoginUserTokenSecret, nextUserTokenValidity);

        var xboxTokenValidity = ValidityDatePair.Create(authSettings.XboxTokenValidityMinutes, timeProvider);
        var xboxToken = new XboxTicketToken(profile.Id, profile.Username);
        var xboxTokenString = JwtUtils.Sign(xboxToken, cryptoSecrets.LoginXboxTokenSecret, xboxTokenValidity);

        return TypedResults.Content(JsonSerializer.Serialize(new OAuthTokenResponse(
            "bearer",
            authSettings.XboxTokenValidityMinutes * 60L,
            scope ?? "service::user.auth.xboxlive.com::MBI_SSL",
            xboxTokenString,
            nextUserTokenString,
            profile.Id.ToString("N")
        )), "application/json");
    }
}
