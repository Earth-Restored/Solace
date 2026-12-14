using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Solace.AuthServer.Features.Common;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.XboxLive.Sisu;

[Handler]
[MapPost("authorize")]
[MapGroup<SisuGroup>]
public sealed partial class SisuAuthorize(
    IHttpContextAccessor httpContextAccessor,
    CryptoSecrets cryptoSecrets,
    IOptions<AuthSettings> authSettingsOption,
    TimeProvider timeProvider,
    ILogger<SisuAuthorize> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Command(
        string AccessToken,
        string AppId,
        string DeviceToken,
        string? Sandbox,
        string? SiteName,
        string? SessionId,
        bool? UseModernGamertag
    );

    private sealed record TokenResponse<TClaims>(
        string IssueInstant,
        string NotAfter,
        string Token,
        TClaims DisplayClaims
    );

    private sealed record Response(
        string DeviceToken,
        TokenResponse<Dictionary<string, Dictionary<string, string>>> TitleToken,
        TokenResponse<Dictionary<string, Dictionary<string, string>[]>> UserToken,
        TokenResponse<Dictionary<string, Dictionary<string, string>[]>> AuthorizationToken,
        string WebPage,
        string Sandbox,
        bool UseModernGamertag
    );

    private async ValueTask<Results<ContentHttpResult, UnauthorizedHttpResult>> HandleAsync(
        Command command,
        CancellationToken cancellationToken)
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        if (JwtUtils.Verify<AuthToken>(command.DeviceToken, cryptoSecrets.LiveAuthTokenSecret, logger, timeProvider)?.Data is not DeviceToken)
        {
            return TypedResults.Unauthorized();
        }

        var accessToken = command.AccessToken.StartsWith("t=", StringComparison.Ordinal) ? command.AccessToken[2..] : command.AccessToken;
        var ticket = JwtUtils.Verify<XboxTicketToken>(accessToken, cryptoSecrets.LoginXboxTokenSecret, logger, timeProvider)?.Data;

        if (ticket is null)
        {
            return TypedResults.Unauthorized();
        }

        var tokenValidity = ValidityDatePair.Create(authSettingsOption.Value.TokenValidityMinutes, timeProvider);

        var titleToken = new TitleToken()
        {
            Tid = SisuUtils.GetTitleId(command.AppId),
        };

        var userToken = new UserToken()
        {
            Xid = ticket.UserId,
            Uhs = ticket.UserId,

            UserId = ticket.UserId,
            Username = ticket.Username,
        };

        var xapiToken = new XapiToken(userToken.UserId, userToken.Username);
        var request = httpContext.Request;

        return SisuUtils.RelaxedJson(new Response(
            command.DeviceToken,
            new(
                tokenValidity.IssuedStr,
                tokenValidity.ExpiresStr,
                JwtUtils.Sign<AuthToken>(titleToken, cryptoSecrets.LiveAuthTokenSecret, tokenValidity),
                new(StringComparer.Ordinal)
                {
                    ["xti"] = new(StringComparer.Ordinal)
                    {
                        ["tid"] = titleToken.Tid,
                    },
                }
            ),
            new(
                tokenValidity.IssuedStr,
                tokenValidity.ExpiresStr,
                JwtUtils.Sign<AuthToken>(userToken, cryptoSecrets.LiveAuthTokenSecret, tokenValidity),
                new(StringComparer.Ordinal)
                {
                    ["xui"] = [
                        new(StringComparer.Ordinal)
                        {
                            ["uhs"] = userToken.Uhs.ToString(),
                        },
                    ],
                }
            ),
            // XSTS token for http://xboxlive.com, same claims as AuthorizeXsts
            new(
                tokenValidity.IssuedStr,
                tokenValidity.ExpiresStr,
                JwtUtils.Sign(xapiToken, cryptoSecrets.LiveXapiTokenSecret, tokenValidity),
                new(StringComparer.Ordinal)
                {
                    ["xui"] = [
                        new(StringComparer.Ordinal)
                        {
                            ["xid"] = XuidUtils.ToNumericString(userToken.Xid),
                            ["uhs"] = userToken.Uhs.ToString(),

                            ["gtg"] = userToken.Username,
                            ["agg"] = "Adult",

                            ["usr"] = "185 190 234",
                            ["prv"] = "184 186 187 188 191 193 195 196 198 199 200 201 203 204 205 206 208 211 217 220 224 227 228 235 238 245 247 249 252 254 255",
                        },
                    ],
                }
            ),
            $"{request.Scheme}://{request.Host}/sisu.xboxlive.com/client",
            command.Sandbox ?? "RETAIL",
            command.UseModernGamertag ?? true
        ));
    }
}
