using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Authentication;
using Solace.ApiServer.Utils;
using Solace.Common.Asp.Auth;
using Solace.Common.Utils;
using Solace.Db.Earth;
using System.Text.RegularExpressions;

namespace Solace.ApiServer.Features.Signin;

[Handler]
[MapPost("api/v1.1/player/profile/{profileID}")]
internal sealed partial class SignIn(
    EarthDbContext earthDb,
    IConfiguration configuration,
    CryptoSecrets cryptoSecrets,
    TimeProvider timeProvider,
    ILogger<SignIn> logger)
{
    internal readonly record struct Command(string ProfileID, HttpContext HttpContext);

    private ValueTask<Results<Ok<EarthApiResponse<SignInResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        CancellationToken cancellationToken)
        => ExecuteAsync(command, earthDb, configuration, cryptoSecrets, timeProvider, logger, cancellationToken);

    internal static async ValueTask<Results<Ok<EarthApiResponse<SignInResponse>>, BadRequest>> ExecuteAsync(
        Command command,
        EarthDbContext earthDb,
        IConfiguration configuration,
        CryptoSecrets cryptoSecrets,
        TimeProvider timeProvider,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        if (command.ProfileID != "signin")
        {
            return TypedResults.BadRequest();
        }

        var signinRequest = await command.HttpContext.Request.Body.AsJsonAsync(AppJsonContext.Default.SigninRequest, cancellationToken);

        if (signinRequest is null)
        {
            LogBadSignInRequestWarning(logger, "Null json");
            return TypedResults.BadRequest();
        }

        if (string.IsNullOrEmpty(signinRequest.SessionTicket) || signinRequest.SessionTicket.Length < 37)
        {
            LogBadSignInRequestWarning(logger, $"Bad request parts ({signinRequest.SessionTicket?.Length ?? 0})");
            return TypedResults.BadRequest();
        }

        const int GuidLength = 36;

        var userIdString = signinRequest.SessionTicket.AsSpan(0, GuidLength);
        var jwt = signinRequest.SessionTicket.AsSpan(GuidLength + 1);

        DateTimeOffset? ticketIssuedAt = null;
        if (Guid.TryParse(userIdString, out var userId))
        {
            var token = JwtUtils.Verify<PlayfabSessionTicket>(jwt.ToString(), cryptoSecrets.PlayfabSessionTicketSecret, logger, timeProvider);

            if (token is null)
            {
                LogBadSignInRequestWarning(logger, "Invalid jwt");
                return TypedResults.BadRequest();
            }

            if (token.Expired is true)
            {
                LogBadSignInRequestDebug(logger, "Expired jwt");
                return TypedResults.BadRequest();
            }

            if (userId != token.Data.UserId)
            {
                LogBadSignInRequestWarning(logger, "Invalid user id does not match token user id");
                return TypedResults.BadRequest();
            }

            ticketIssuedAt = token.Issued;
        }
        else
        {
            var localLoginOnly = configuration.GetValue("Authentication:LocalLoginOnly", defaultValue: true);
            if (localLoginOnly)
            {
                LogMicrosoftLoginDisabled(logger);
                return TypedResults.BadRequest();
            }

            var dashIndex = signinRequest.SessionTicket.IndexOf('-');
            if (dashIndex is -1 || dashIndex == signinRequest.SessionTicket.Length - 1)
            {
                LogBadSignInRequestWarning(logger, "Bad parts");
                return TypedResults.BadRequest();
            }

            userIdString = signinRequest.SessionTicket.AsSpan(0, dashIndex);

            if (!GetPlayfabUserIdRegex().IsMatch(userIdString))
            {
                LogBadSignInRequestWarning(logger, $"User id not match ({userIdString})");
                return TypedResults.BadRequest();
            }

            userId = ProfileIdTranslator.ToGuid(userIdString);

            await earthDb.EnsureAccountExists(userId);
        }

        var profileStatus = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == userId)
            .Select(profile => new { profile.IsBanned, profile.TokensRevokedBefore })
            .FirstOrDefaultAsync(cancellationToken);

        if (profileStatus is null
            || profileStatus.IsBanned
            || (ticketIssuedAt.HasValue && profileStatus.TokensRevokedBefore is { } revokedBefore && ticketIssuedAt.Value < revokedBefore))
        {
            LogBadSignInRequestWarning(logger, "Account is banned or session revoked");
            return TypedResults.BadRequest();
        }

        await TutorialTokenSeeder.EnsureTutorialSeededAsync(earthDb, userId, cancellationToken);

        var authToken = GenoaToken.Create(userId, timeProvider.GetUtcNow().AddHours(1), cryptoSecrets.GenoaAuthTokenSecret.AsSpan());

        return TypedResults.Ok(new EarthApiResponse<SignInResponse>(new(
            authToken,
            "/1",
            new object(),
            null,
            null,
            null,
            new object(),
            new object()
        )));
    }

    [GeneratedRegex("^[0-9A-F]{15,16}$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex GetPlayfabUserIdRegex();

    [LoggerMessage(Level = LogLevel.Debug, Message = "Bad sign in request - {Reason}")]
    private static partial void LogBadSignInRequestDebug(ILogger logger, string Reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bad sign in request - {Reason}")]
    private static partial void LogBadSignInRequestWarning(ILogger logger, string Reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Microsoft login attempt - local login only is enabled")]
    private static partial void LogMicrosoftLoginDisabled(ILogger logger);
}
