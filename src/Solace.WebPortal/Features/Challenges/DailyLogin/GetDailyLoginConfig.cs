using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Features.Seasons;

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

        var translationsByKey = await ChallengeUtils.LoadTranslationsByKeyAsync(earthDb, challenges.Select(challenge => challenge.Id), cancellationToken);
        var crystalId = DailyLoginConfigValidator.CommonAdventureCrystalId;

        var dayDtos = new List<DailyLoginRewardDayDto>(7);
        foreach (var day in days)
        {
            var mappedRewards = SeasonUtils.MapRewards(day.Rewards);
            var hasCrystal = mappedRewards.Items.Any(item => item.Id == crystalId && item.Amount > 0);
            var nonCrystalItems = mappedRewards.Items.Where(item => item.Id != crystalId).ToList();
            var displayRewards = mappedRewards with { Items = nonCrystalItems, };

            dayDtos.Add(new DailyLoginRewardDayDto(
                day.Id,
                day.Order,
                hasCrystal,
                displayRewards,
                ChallengeUtils.ExtractTranslations(day.Id, translationsByKey)
            ));
        }

        return TypedResults.Ok(new DailyLoginConfigDto(
            root.Id,
            ChallengeUtils.ExtractTranslations(root.Id, translationsByKey),
            dayDtos
        ));
    }
}
