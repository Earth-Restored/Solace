using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;

namespace Solace.WebPortal.Features.Challenges.DailyLogin;

[Handler]
[MapGet("daily-login")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.ViewSeasonsAndChallenges)]
public static partial class GetDailyLoginConfig
{
    public sealed record Query;

    private static async ValueTask<Results<Ok<DailyLoginConfigDto>, NotFound>> HandleAsync(
        Query _,
        EarthDbContext earthDb,
        CancellationToken cancellationToken
    )
    {
        var challenges = await earthDb.Challenges
            .AsNoTracking()
            .Where(challenge => challenge.Duration == ChallengeDurationEF.SignIn)
            .OrderBy(challenge => challenge.Order)
            .ToListAsync(cancellationToken);

        var root = challenges.FirstOrDefault(challenge => challenge.Order is 0);
        var days = challenges.Where(challenge => challenge.Order is >= 1 and <= 7).OrderBy(challenge => challenge.Order).ToList();
        if (root is null || days.Count is not 7)
        {
            return TypedResults.NotFound();
        }

        var dto = await ChallengeUtils.BuildDailyLoginConfigDtoAsync(earthDb, root, days, cancellationToken);
        return TypedResults.Ok(dto);
    }
}
