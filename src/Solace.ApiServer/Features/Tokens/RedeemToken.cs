using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.ObjectStore.Client;
using Solace.StaticData;

namespace Solace.ApiServer.Features.Tokens;

[Handler]
[MapPost("player/tokens/{tokenId}/redeem")]
[MapGroup<ApiV1Group>]
internal static partial class RedeemToken
{
    internal readonly record struct Command(Guid TokenId, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<RedeemedPlayerTokenResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        ObjectStoreClient objectStore,
        StaticDataProvider staticData,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var requestStartedOn = command.HttpContext.GetTimestamp();

        var results = new ResultsEF.Builder();
        var removedToken = await TokenUtils.RedeemTokenAsync(earthDb, results, objectStore, accountId, command.TokenId, requestStartedOn, staticData, challengeService, cancellationToken);

        if (removedToken is not null)
        {
            var buildResults = await results.BuildAsync(earthDb, accountId, cancellationToken);
            var updates = new EarthUpdatesResponse(buildResults);
            return TypedResults.Ok(new EarthApiResponse<RedeemedPlayerTokenResponse>(new(TokenHelpers.TokenToApiResponse(removedToken), updates.Map), updates));
        }

        return TypedResults.BadRequest();
    }
}
