using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.Tappable;

[Handler]
[MapGet("tappable/{challengeId:guid}")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetTappableChallenge
{
    public sealed record Query([property: FromRoute] Guid ChallengeId);

    private static async ValueTask<Results<Ok<TappableChallengeDto>, NotFound>> HandleAsync(
        Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken
    )
    {
        var challenge = await earthDb.Challenges
            .AsNoTracking()
            .FirstOrDefaultAsync(challenge => challenge.Id == query.ChallengeId && challenge.Duration == ChallengeDurationEF.PersonalContinuous, cancellationToken);

        if (challenge is null)
        {
            return TypedResults.NotFound();
        }

        var dtos = await ChallengeUtils.ToTappableDtosAsync(earthDb, [challenge], cancellationToken);
        return TypedResults.Ok(dtos[0]);
    }
}
