using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.Daily;

[Handler]
[MapGet("daily")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetDailyChallenges
{
    public sealed record Query;

    private static async ValueTask<List<DailyChallengeDto>> HandleAsync(
        Query _,
        EarthDbContext earthDb,
        CancellationToken cancellationToken
    )
    {
        var challenges = await earthDb.Challenges
            .AsNoTracking()
            .Where(challenge => challenge.Duration == ChallengeDurationEF.PersonalTimed)
            .OrderBy(challenge => challenge.CategoryKey)
            .ThenBy(challenge => challenge.Id)
            .ToListAsync(cancellationToken);

        return await ChallengeUtils.ToDailyDtosAsync(earthDb, challenges, cancellationToken);
    }
}
