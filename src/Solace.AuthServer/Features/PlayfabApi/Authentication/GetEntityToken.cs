using System.Diagnostics;
using System.Text.Json.Serialization;
using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Solace.Common.Asp.Auth;

namespace Solace.AuthServer.Features.PlayfabApi.Authentication;

[Handler]
[MapPost("Authentication/GetEntityToken")]
[MapGroup<PlayfabApiGroup>]
public sealed partial class GetEntityToken(
    CryptoSecrets cryptoSecrets,
    IHttpContextAccessor httpContextAccessor,
    IOptions<AuthSettings> authSettingsOption,
    TimeProvider timeProvider,
    ILogger<GetEntityToken> logger
)
{
    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Command(
        RequestEntity Entity
    );

    [JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
    public sealed record Response(
        string EntityToken,
        DateTime TokenExpiration,
        ResponseEntity Entity
    );

    private async ValueTask<Results<Ok<OkResponse<Response>>, ForbidHttpResult, BadRequest>> HandleAsync(
        Command command,
        CancellationToken cancellationToken
    )
    {
        var httpContext = httpContextAccessor.HttpContext;
        Debug.Assert(httpContext is not null);

        var tokenUnion = PlayfabApiUtils.PlayfabAuth(cryptoSecrets, httpContext.Request, logger);

        if (tokenUnion is not EntityToken token)
        {
            var results = (Results<ForbidHttpResult, BadRequest>)tokenUnion.Value!;
            return results.Result is ForbidHttpResult forbid ? forbid : (BadRequest)results.Result;
        }

        switch (command.Entity.Type)
        {
            case "master_player_account":
                {
                    if (token.Type is not "title_player_account" || token.Id != command.Entity.Id)
                    {
                        return TypedResults.Forbid();
                    }

                    if (command.Entity.Id is null)
                    {
                        return TypedResults.BadRequest();
                    }

                    var entityTokenValidity = ValidityDatePair.Create(authSettingsOption.Value.EntityTokenValidityMinutes, timeProvider);
                    var entityToken = new EntityToken(command.Entity.Id.Value, command.Entity.Type);
                    var entityTokenSting = JwtUtils.Sign(entityToken, cryptoSecrets.PlayfabEntityTokenSecret, entityTokenValidity);

                    return TypedResults.Ok(new OkResponse<Response>(
                        200,
                        "OK",
                        new Response(
                            entityTokenSting,
                            entityTokenValidity.ExpiresDT,
                            new(
                               entityToken.Id,
                               entityToken.Type,
                               entityToken.Type
                            )
                        )
                    ));
                }

            default:
                return TypedResults.BadRequest();
        }
    }
}