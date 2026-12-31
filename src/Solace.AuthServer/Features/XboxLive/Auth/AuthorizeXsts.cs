using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Solace.AuthServer.Features.Common;
using Solace.AuthServer.Features.Multiplayer;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.XboxLive.Auth;

[Handler]
[MapPost("xsts.auth.xboxlive.com/xsts/authorize")]
public sealed partial class AuthorizeXsts(
    CryptoSecrets cryptoSecrets,
    IOptions<AuthSettings> authSettingsOption,
    TimeProvider timeProvider,
    ILogger<AuthorizeXsts> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Command(
        Command.PropertiesR Properties,
        string RelyingParty,
        string TokenType
    )
    {
        [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
        public sealed record PropertiesR(
            string SandboxId,
            string DeviceToken,
            string TitleToken,
            string[] UserTokens
        );
    }

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        string IssueInstant,
        string NotAfter,
        string Token,
        Dictionary<string, Dictionary<string, string>[]> DisplayClaims
    );

    private async ValueTask<Results<Ok<Response>, UnauthorizedHttpResult, BadRequest>> HandleAsync(
       Command command,
       CancellationToken cancellationToken)
    {
        var authSettings = authSettingsOption.Value;

        if (command.Properties.UserTokens.Length is not 1)
        {
            return TypedResults.BadRequest();
        }

        var deviceTokenAuth = JwtUtils.Verify<AuthToken>(command.Properties.DeviceToken, cryptoSecrets.LiveAuthTokenSecret, logger, timeProvider)?.Data;
        var titleTokenAuth = JwtUtils.Verify<AuthToken>(command.Properties.TitleToken, cryptoSecrets.LiveAuthTokenSecret, logger, timeProvider)?.Data;
        var userTokenAuth = JwtUtils.Verify<AuthToken>(command.Properties.UserTokens[0], cryptoSecrets.LiveAuthTokenSecret, logger, timeProvider)?.Data;

        if (deviceTokenAuth is not DeviceToken || titleTokenAuth is not TitleToken || userTokenAuth is not UserToken userToken)
        {
            return TypedResults.Unauthorized();
        }

        var relyingParty = NormalizeRelyingParty(command.RelyingParty);
        var numericXid = !string.Equals(relyingParty, command.RelyingParty, StringComparison.Ordinal);

        switch (relyingParty)
        {
            case "http://xboxlive.com":
                {
                    var tokenValidity = ValidityDatePair.Create(authSettings.TokenValidityMinutes, timeProvider);
                    var token = new XapiToken(userToken.UserId, userToken.Username);

                    return TypedResults.Ok(new Response(
                        tokenValidity.IssuedStr,
                        tokenValidity.ExpiresStr,
                        JwtUtils.Sign(token, cryptoSecrets.LiveXapiTokenSecret, tokenValidity),
                        new(StringComparer.Ordinal)
                        {
                            ["xui"] = [
                                new(StringComparer.Ordinal)
                                {
                                    ["xid"] = numericXid ? XuidUtils.ToNumericString(userToken.Xid) : userToken.Xid.ToString(),
                                    ["uhs"] = userToken.Uhs.ToString(),

                                    ["gtg"] = userToken.Username,
                                    ["agg"] = "Adult",

                                    ["usr"] = "185 190 234",
                                    ["prv"] = "184 186 187 188 191 193 195 196 198 199 200 201 203 204 205 206 208 211 217 220 224 227 228 235 238 245 247 249 252 254 255"
                                },
                            ]
                        }
                    ));
                }

            case "http://events.xboxlive.com":
                {
                    var tokenValidity = ValidityDatePair.Create(authSettings.TokenValidityMinutes, timeProvider);
                    var token = new XapiToken(userToken.UserId, userToken.Username);

                    return TypedResults.Ok(new Response(
                       tokenValidity.IssuedStr,
                       tokenValidity.ExpiresStr,
                       JwtUtils.Sign(token, cryptoSecrets.LiveXapiTokenSecret, tokenValidity),
                       new(StringComparer.Ordinal)
                       {
                           ["xui"] = [
                                new(StringComparer.Ordinal)
                                {
                                    ["uhs"] = userToken.Uhs.ToString(),
                                },
                           ]
                       }
                   ));
                }

            case "https://b980a380.minecraft.playfabapi.com/":
                {
                    var tokenValidity = ValidityDatePair.Create(authSettings.TokenValidityMinutes, timeProvider);
                    var token = new PlayfabXboxToken(userToken.UserId);

                    return TypedResults.Ok(new Response(
                       tokenValidity.IssuedStr,
                       tokenValidity.ExpiresStr,
                       JwtUtils.Sign(token, cryptoSecrets.LivePlayfabTokenSecret, tokenValidity),
                       new(StringComparer.Ordinal)
                       {
                           ["xui"] = [
                                new(StringComparer.Ordinal)
                                {
                                    ["uhs"] = userToken.Uhs.ToString(),
                                },
                           ]
                       }
                   ));
                }

            case "https://multiplayer.minecraft.net/":
                {
                    var tokenValidity = ValidityDatePair.Create(authSettings.TokenValidityMinutes, timeProvider);
                    var token = new MultiplayerXstsToken(userToken.UserId, userToken.Username, userToken.Xid);

                    return TypedResults.Ok(new Response(
                        tokenValidity.IssuedStr,
                        tokenValidity.ExpiresStr,
                        JwtUtils.Sign(token, cryptoSecrets.LiveXapiTokenSecret, tokenValidity),
                        new(StringComparer.Ordinal)
                        {
                            ["xui"] = [
                                new(StringComparer.Ordinal)
                                {
                                    ["xid"] = XuidUtils.ToNumericString(userToken.Xid),
                                    ["uhs"] = userToken.Uhs.ToString(),
                                    ["gtg"] = userToken.Username,
                                },
                            ]
                        }
                    ));
                }

            default:
                LogUnknownRelyingParty(command.RelyingParty);
                return TypedResults.BadRequest();
        }
    }

    // The patched iOS client prefixes redirected relying parties with the server address,
    // e.g. http://server:8080/xboxlive.com instead of http://xboxlive.com
    private static string NormalizeRelyingParty(string relyingParty)
    {
        var schemeEnd = relyingParty.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd < 0)
        {
            return relyingParty;
        }

        var rest = relyingParty[(schemeEnd + 3)..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        if (slash < 0 || slash == rest.Length - 1)
        {
            return relyingParty;
        }

        var redirected = rest[(slash + 1)..];
        if (redirected.EndsWith("xboxlive.com", StringComparison.Ordinal))
        {
            return $"http://{redirected}";
        }

        if (redirected.EndsWith("multiplayer.minecraft.net/", StringComparison.Ordinal) || redirected.EndsWith("multiplayer.minecraft.net", StringComparison.Ordinal))
        {
            return "https://multiplayer.minecraft.net/";
        }

        return relyingParty;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unknown XSTS relying party: {RelyingParty}")]
    private partial void LogUnknownRelyingParty(string relyingParty);
}