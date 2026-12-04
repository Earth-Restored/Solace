using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.Journal;

[Handler]
[MapGet("journal")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetJournalChallenges
{
    public sealed record Query;

    private static async ValueTask<List<JournalChallengeDto>> HandleAsync(
        Query _,
        EarthDbContext earthDb,
        CancellationToken cancellationToken
    )
    {
        var challenges = await earthDb.Challenges
            .AsNoTracking()
            .Where(challenge => challenge.Type == ChallengeTypeEF.Journal)
            .OrderBy(challenge => challenge.CategoryKey)
            .ThenBy(challenge => challenge.Order)
            .ThenBy(challenge => challenge.Id)
            .ToListAsync(cancellationToken);

        return await JournalChallengeUtils.ToDtosAsync(earthDb, challenges, cancellationToken);
    }
}
