using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Solace.ApiServer.Services;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}")]
internal sealed class ChallengesController : SolaceControllerBase
{
    private readonly EarthDbContext _earthDb;
    private readonly ChallengeService _challengeService;

    public ChallengesController(EarthDbContext earthDb, ChallengeService challengeService)
    {
        _earthDb = earthDb;
        _challengeService = challengeService;
    }

    [HttpGet("player/challenges")]
    public async Task<Results<Ok<EarthApiResponse<ChallengesResponse>>, BadRequest>> GetChallenges(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var (response, hasUpdates) = await _challengeService.GetChallengesResponseAsync(_earthDb, profileId, results, cancellationToken);
        if (hasUpdates)
        {
            var updates = new EarthUpdatesResponse(await results.BuildAsync(_earthDb, profileId, cancellationToken));
            return TypedResults.Ok(new EarthApiResponse<ChallengesResponse>(response, updates));
        }

        return TypedResults.Ok(new EarthApiResponse<ChallengesResponse>(response));
    }

    [HttpPut("challenges/season/active/{id}")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> SetActiveSeasonChallenge(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var success = await _challengeService.SetActiveSeasonChallengeAsync(_earthDb, profileId, id, results, cancellationToken);
        if (!success)
        {
            return TypedResults.BadRequest();
        }

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, profileId, cancellationToken))));
    }

    [HttpPost("challenges/timed/generate")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> GenerateTimedChallenges(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        await _challengeService.GenerateTimedChallengesAsync(_earthDb, profileId, results, cancellationToken);

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, profileId, cancellationToken))));
    }

    [HttpDelete("challenges/continuous/{id}/remove")]
    public async Task<Results<Ok<EarthApiResponse>, BadRequest>> RemoveContinuousChallenge(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var profileId))
        {
            return TypedResults.BadRequest();
        }

        var results = new ResultsEF.Builder();
        var removed = await ChallengeService.RemoveContinuousChallengeAsync(_earthDb, profileId, id, results, cancellationToken);
        if (!removed)
        {
            return TypedResults.BadRequest();
        }

        return TypedResults.Ok(new EarthApiResponse(new EarthUpdatesResponse(await results.BuildAsync(_earthDb, profileId, cancellationToken))));
    }
}
