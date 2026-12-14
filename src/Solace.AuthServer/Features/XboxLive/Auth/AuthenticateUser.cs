using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Solace.AuthServer.Features.Common;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.XboxLive.Auth;

[Handler]
[MapPost("user.auth.xboxlive.com/user/authenticate")]
public sealed partial class AuthenticateUser(
    CryptoSecrets cryptoSecrets,
    IOptions<AuthSettings> authSettingsOption,
    TimeProvider timeProvider,
    ILogger<AuthenticateUser> logger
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
            string AuthMethod,
            string RpsTicket,
            string SiteName
        );
    }

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        string IssueInstant,
        string NotAfter,
        string Token,
        Dictionary<string, Dictionary<string, string>[]> DisplayClaims
    );

    private async ValueTask<Results<Ok<Response>, UnauthorizedHttpResult>> HandleAsync(
       Command command,
       CancellationToken cancellationToken)
    {
        var ticket = JwtUtils.Verify<XboxTicketToken>(command.Properties.RpsTicket, cryptoSecrets.LoginXboxTokenSecret, logger, timeProvider)?.Data;

        if (ticket is null)
        {
            return TypedResults.Unauthorized();
        }

        var tokenValidity = ValidityDatePair.Create(authSettingsOption.Value.TokenValidityMinutes, timeProvider);
        var token = new UserToken()
        {
            Xid = ticket.UserId,
            Uhs = ticket.UserId,

            UserId = ticket.UserId,
            Username = ticket.Username,
        };

        return TypedResults.Ok(new Response(
            tokenValidity.IssuedStr,
            tokenValidity.ExpiresStr,
            JwtUtils.Sign<AuthToken>(token, cryptoSecrets.LiveAuthTokenSecret, tokenValidity),
            new(StringComparer.Ordinal)
            {
                ["xui"] = [
                    new(StringComparer.Ordinal)
                    {
                        ["uhs"] = token.Uhs.ToString(),
                    },
                ],
            }
        ));
    }
}