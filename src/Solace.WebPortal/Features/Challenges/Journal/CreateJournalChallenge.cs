using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.EventBus.Client;
using Solace.StaticData;
using Solace.WebPortal.Common;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges.Journal;

[Handler]
[MapPost("journal")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class CreateJournalChallenge
{
    private static async ValueTask<Results<Ok<JournalChallengeDto>, BadRequest<string>>> HandleAsync(
        SaveJournalChallengeCommand command,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var (validationError, canonicalCategory) = JournalChallengeUtils.ValidateSaveCommand(command, staticData);
        if (validationError is not null || canonicalCategory is null)
        {
            return TypedResults.BadRequest(validationError ?? "Invalid journal category.");
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenge = new ChallengeDefinitionEF
        {
            Id = Guid.CreateVersion7(),
            SeasonId = null,
            Category = ChallengeCategoryEF.Journal,
            Duration = ChallengeDurationEF.Career,
            Type = ChallengeTypeEF.Journal,
            CategoryKey = canonicalCategory,
            IsEnabled = command.IsEnabled,
            ParentId = null,
            PrerequisiteIds = [],
            PrerequisiteLogicalCondition = LogicalConditionEF.And,
            Order = command.Order,
            TotalThreshold = command.TotalThreshold,
            ObjectiveType = ObjectiveTypeEF.JournalItemUnlocked,
            ObjectiveTarget = staticData.Catalog.ItemJournalGroupsCatalog.GetGroupId(canonicalCategory),
            IsFinalSeasonChallenge = false,
            Rewards = SeasonUtils.MapRewardsToDb(command.Rewards),
        };

        earthDb.Challenges.Add(challenge);

        await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, challenge.Id, command.Translations, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        var dto = await JournalChallengeUtils.ToDtoAsync(earthDb, challenge, cancellationToken);
        return TypedResults.Ok(dto);
    }
}
