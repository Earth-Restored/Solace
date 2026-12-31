using System.Globalization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;

namespace Solace.AuthServer.Features.Live.Login;

[Handler]
[MapPost("ppsecure/reauthenticate")]
[MapGroup<LiveLoginGroup>]
[Authorize]
public sealed partial class Reauthenticate(
    EarthDbContext earthDb,
    CryptoSecrets cryptoSecrets,
    IOptions<AuthSettings> authSettings,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider,
    ILogger<Reauthenticate> logger)
{
    public sealed record Command
    {
        [FromForm(Name = "userToken")]
        public required string UserToken { get; init; }
    }

    private async ValueTask<Results<Ok<LoginResponse>, NotFound<string>, BadRequest<string>, UnauthorizedHttpResult, ForbidHttpResult>> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
    {
        var user = httpContextAccessor.HttpContext?.User;
        if (user?.Identity?.IsAuthenticated is not true
            || !long.TryParse(user.FindFirst("sub")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var accountId))
        {
            return TypedResults.Unauthorized();
        }

        if (string.IsNullOrWhiteSpace(command.UserToken))
        {
            return TypedResults.BadRequest("Invalid user token");
        }

        var existingToken = JwtUtils.Verify<UserToken>(command.UserToken, cryptoSecrets.LoginUserTokenSecret, logger, timeProvider, allowExpired: true);
        if (existingToken is null)
        {
            return TypedResults.Forbid();
        }

        var profile = await earthDb.Profiles
            .AsNoTracking()
            .FirstOrDefaultAsync(profile => profile.Id == existingToken.Data.ProfileId, cancellationToken);

        if (profile is null || string.IsNullOrEmpty(profile.Username))
        {
            return TypedResults.NotFound("Profile not found");
        }

        if (profile.WebPortalAccountId != accountId || profile.IsBanned)
        {
            return TypedResults.Forbid();
        }

        var tokenValidity = ValidityDatePair.Create(authSettings.Value.UserTokenValidityMinutes, timeProvider);
        var sessionKey = SessionKeySealer.GenerateSessionKey();
        var sessionKeyBase64 = Convert.ToBase64String(sessionKey);
        var sealedSessionKey = SessionKeySealer.Seal(sessionKey, cryptoSecrets.LoginUserTokenSecret);
        var newToken = new UserToken(
            profile.Id,
            profile.Username,
            sealedSessionKey
        );
        var tokenString = JwtUtils.Sign(newToken, cryptoSecrets.LoginUserTokenSecret, tokenValidity);

        return TypedResults.Ok(new LoginResponse(
            profile.Id,
            profile.Username,
            profile.Username,
            profile.Username,
            tokenString,
            tokenValidity.IssuedStr,
            tokenValidity.ExpiresStr,
            sessionKeyBase64
        ));
    }
}