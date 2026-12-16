using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.EventBus.Client;
using Solace.StaticData;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;
using Solace.WebPortal.Features.Challenges.Journal;
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges.DailyLogin;

[Handler]
[MapPut("daily-login")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class UpdateDailyLoginConfig
{
    private static async ValueTask<Results<Ok<DailyLoginConfigDto>, NotFound, BadRequest<string>>> HandleAsync(
        SaveDailyLoginConfigCommand command,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var validation = DailyLoginConfigValidator.Validate(command);
        List<string> errors = [.. validation.Errors];

        if (command.Days is not null)
        {
            foreach (var day in command.Days)
            {
                ChallengeUtils.ValidateCatalogReferences(null, day.Rewards, staticData, $"Day {day.Day}", errors);
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.BadRequest(string.Join("\n", errors));
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenges = await earthDb.Challenges
            .AsTracking()
            .Where(challenge => challenge.Duration == ChallengeDurationEF.SignIn)
            .OrderBy(challenge => challenge.Order)
            .ToListAsync(cancellationToken);

        var root = challenges.FirstOrDefault(challenge => challenge.Order is 0);
        var daysByOrder = challenges.Where(challenge => challenge.Order is >= 1 and <= 7).ToDictionary(challenge => challenge.Order);
        if (root is null || daysByOrder.Count is not 7)
        {
            return TypedResults.NotFound();
        }

        await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, root.Id, command.RootTranslations, cancellationToken);

        var crystalId = DailyLoginConfigValidator.CommonAdventureCrystalId;
        foreach (var dayDto in command.Days!)
        {
            var dayEntity = daysByOrder[dayDto.Day];
            var nonCrystalItems = dayDto.Rewards.Items
                .Where(item => item.Id != crystalId && item.Amount > 0)
                .ToList();

            if (dayDto.IncludeDailyCrystal)
            {
                nonCrystalItems.Insert(0, new SeasonRewardItemDto(crystalId, 1));
            }

            var composedRewards = dayDto.Rewards with { Items = nonCrystalItems };
            dayEntity.Rewards = SeasonUtils.MapRewardsToDb(composedRewards);

            await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, dayEntity.Id, dayDto.Translations, cancellationToken);
        }

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await ChallengeUtils.PublishChallengeUpdateAsync(eventBus, cancellationToken);

        var dto = await ChallengeUtils.BuildDailyLoginConfigDtoAsync(earthDb, root, [.. daysByOrder.Values], cancellationToken);
        return TypedResults.Ok(dto);
    }
}
