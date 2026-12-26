using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Challenges;

[Handler]
[MapPost("challenges/timed/generate")]
[MapGroup<ApiV1Group>]
internal static partial class GenerateTimedChallenges
{
    internal readonly record struct Command(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        ChallengeService challengeService,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        await challengeService.GenerateTimedChallengesAsync(earthDb, profileId, results, cancellationToken);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(earthDb, profileId, cancellationToken))));
    }
}
