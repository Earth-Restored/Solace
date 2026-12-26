using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Challenges;

[Handler]
[MapGet("player/challenges")]
[MapGroup<ApiV1Group>]
internal static partial class GetChallenges
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<ChallengesResponse>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var (response, hasUpdates) = await challengeService.GetChallengesResponseAsync(earthDb, profileId, results, cancellationToken);
        if (hasUpdates)
        {
            var updates = new EarthUpdatesResponse(await results.BuildAsync(earthDb, profileId, cancellationToken));
            return TypedResults.Ok(new EarthApiResponse<ChallengesResponse>(response, updates));
        }

        return TypedResults.Ok(new EarthApiResponse<ChallengesResponse>(response));
    }
}
