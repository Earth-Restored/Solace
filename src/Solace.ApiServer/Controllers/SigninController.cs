using Asp.Versioning;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using System.Text.RegularExpressions;
using Solace.Common.Utils;
using Solace.Db.Earth;
using Microsoft.AspNetCore.DataProtection;
using Solace.ApiServer.Authentication;
using Solace.Common.Asp.Auth;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Controllers;

[ApiVersion("1.1")]
internal sealed partial class SigninController : SolaceControllerBase
{
    private readonly EarthDbContext _earthDb;
    private readonly bool _localLoginOnly;
    private readonly ITimeLimitedDataProtector _protector;
    private readonly CryptoSecrets _cryptoSecrets;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SigninController> _logger;

    public SigninController(EarthDbContext earthDb, IConfiguration configuration, IDataProtectionProvider dataProtectionProvider, CryptoSecrets cryptoSecrets, TimeProvider timeProvider, ILogger<SigninController> logger)
    {
        _earthDb = earthDb;
        _localLoginOnly = configuration.GetValue<bool>("Authentication:LocalLoginOnly");
        _protector = dataProtectionProvider.CreateProtector(GenoaAuthenticationHandler.DataProtectionPurpose).ToTimeLimitedDataProtector();
        _cryptoSecrets = cryptoSecrets;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    internal sealed record SignInResponse(
        string AuthenticationToken,
        string BasePath,
        object ClientProperties,
        object? MixedReality,
        object? MrToken,
        object? Streams,
        object Tokens,
        object Updates
    );

    [HttpPost("api/v{version:apiVersion}/player/profile/{profileID}")]
    [HttpPost("1/api/v{version:apiVersion}/player/profile/{profileID}")]
    public async Task<Results<Ok<EarthApiResponse<SignInResponse>>, BadRequest>> SignIn(string profileID, CancellationToken cancellationToken)
    {
        if (profileID != "signin")
        {
            return TypedResults.BadRequest();
        }

        var signinRequest = await Request.Body.AsJsonAsync(AppJsonContext.Default.SigninRequest, cancellationToken);

        if (signinRequest is null)
        {
            LogBadSignInRequestWarning("Null json");
            return TypedResults.BadRequest();
        }

        if (signinRequest.SessionTicket.Length < 37)
        {
            LogBadSignInRequestWarning($"Bad request parts ({signinRequest.SessionTicket.Length})");
            return TypedResults.BadRequest();
        }

        const int GuidLength = 36;

        var userIdString = signinRequest.SessionTicket.AsSpan(0, GuidLength);
        var jwt = signinRequest.SessionTicket.AsSpan(GuidLength + 1);

        if (Guid.TryParse(userIdString, out var userId))
        {
            var token = JwtUtils.Verify<PlayfabSessionTicket>(jwt.ToString(), _cryptoSecrets.PlayfabSessionTicketSecret, _logger, _timeProvider);

            if (token is null)
            {
                LogBadSignInRequestWarning("Invalid jwt");
                return TypedResults.BadRequest();
            }

            if (token.Expired is true)
            {
                LogBadSignInRequestDebug("Expired jwt");
                return TypedResults.BadRequest();
            }

            if (userId != token.Data.UserId)
            {
                LogBadSignInRequestWarning("Invalid user id does not match token user id");
                return TypedResults.BadRequest();
            }
        }
        else
        {
            if (_localLoginOnly)
            {
                LogMicrosoftLoginDisabled();
                return TypedResults.BadRequest();
            }

            var dashIndex = signinRequest.SessionTicket.IndexOf('-');
            if (dashIndex is -1 || dashIndex == signinRequest.SessionTicket.Length - 1)
            {
                LogBadSignInRequestWarning("Bad parts");
                return TypedResults.BadRequest();
            }

            userIdString = signinRequest.SessionTicket.AsSpan(0, dashIndex);
            // jwt = signinRequest.SessionTicket.AsSpan(dashIndex + 1);

            if (!GetPlayfabUserIdRegex().IsMatch(userIdString))
            {
                LogBadSignInRequestWarning($"User id not match ({userIdString})");
                return TypedResults.BadRequest();
            }

            userId = ProfileIdTranslator.ToGuid(userIdString);

            await _earthDb.EnsureAccountExists(userId);
        }

        // TODO: make the time configurable
        var authToken = _protector.Protect(userId.ToString(), TimeSpan.FromHours(1));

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

    internal sealed record SigninRequest(
        double Latitude,
        double Longitude,
        string DeviceId,
        string DeviceOS,
        string DeviceToken,
        string Language,
        string SessionTicket,
        object Streams
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "Bad sign in request - {Reason}")]
    private partial void LogBadSignInRequestDebug(string Reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bad sign in request - {Reason}")]
    private partial void LogBadSignInRequestWarning(string Reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Microsoft login attempt - local login only is enabled")]
    private partial void LogMicrosoftLoginDisabled();
}
