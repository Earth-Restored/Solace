using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.Tappable;

[Handler]
[MapGet("tappable")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetTappableChallenges
{
    public sealed record Query;

    private static async ValueTask<List<TappableChallengeDto>> HandleAsync(
        Query _,
        EarthDbContext earthDb,
        CancellationToken cancellationToken
    )
    {
        var challenges = await earthDb.Challenges
            .AsNoTracking()
            .Where(challenge => challenge.Duration == ChallengeDurationEF.PersonalContinuous)
            .OrderBy(challenge => challenge.Rarity)
            .ThenBy(challenge => challenge.CategoryKey)
            .ThenBy(challenge => challenge.Id)
            .ToListAsync(cancellationToken);

        return await ChallengeUtils.ToTappableDtosAsync(earthDb, challenges, cancellationToken);
    }
}
