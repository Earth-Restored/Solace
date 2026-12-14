using System.Collections.Frozen;
using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.XboxLive.Sisu;

[Handler]
[MapPost("authenticate")]
[MapGroup<SisuGroup>]
public sealed partial class SisuAuthenticate(
    IHttpContextAccessor httpContextAccessor,
    CryptoSecrets cryptoSecrets,
    TimeProvider timeProvider,
    ILogger<SisuAuthenticate> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Command(
        string AppId,
        string RedirectUri,
        string DeviceToken,
        string? Sandbox,
        string? TokenType,
        string[]? Offers,
        Dictionary<string, string>? Query
    );

    private sealed record Response(
        string MsaOauthRedirect,
        IReadOnlyDictionary<string, string> MsaRequestParameters
    );

    private async ValueTask<Results<ContentHttpResult, UnauthorizedHttpResult, BadRequest>> HandleAsync(
        Command command,
        CancellationToken cancellationToken)
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        if (JwtUtils.Verify<AuthToken>(command.DeviceToken, cryptoSecrets.LiveAuthTokenSecret, logger, timeProvider)?.Data is not DeviceToken)
        {
            return TypedResults.Unauthorized();
        }

        if (!command.RedirectUri.StartsWith("ms-xal-", StringComparison.OrdinalIgnoreCase))
        {
            return TypedResults.BadRequest();
        }

        var query = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (command.Query is not null)
        {
            foreach (var (key, value) in command.Query)
            {
                query[key] = value;
            }
        }

        query["client_id"] = command.AppId;
        query["redirect_uri"] = command.RedirectUri;
        query["response_type"] = "code";

        var request = httpContext.Request;
        var redirect = $"{request.Scheme}://{request.Host}/login.live.com/ppsecure/oauth20_authorize.srf{QueryString.Create(query)}";

        httpContext.Response.Headers["X-SessionId"] = Guid.NewGuid().ToString("N");

        return SisuUtils.RelaxedJson(new Response(redirect, FrozenDictionary<string, string>.Empty));
    }
}
