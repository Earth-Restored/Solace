using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.ApiServer.Services;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Features.Challenges;

[Handler]
[MapDelete("challenges/continuous/{id}/remove")]
[MapGroup<ApiV1Group>]
internal static partial class RemoveContinuousChallenge
{
    internal readonly record struct Command(Guid Id, HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse>, BadRequest>> HandleAsync(
        [AsParameters] Command command,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!command.HttpContext.TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var removed = await ChallengeService.RemoveContinuousChallengeAsync(earthDb, profileId, command.Id, results, cancellationToken);
        if (!removed)
        {
            return TypedResults.BadRequest();
        }

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(earthDb, profileId, cancellationToken))));
    }
}
