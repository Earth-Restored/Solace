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
using Solace.WebPortal.Features.Challenges.Journal;
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges.Tappable;

[Handler]
[MapPost("tappable")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class CreateTappableChallenge
{
    private static async ValueTask<Results<Ok<TappableChallengeDto>, BadRequest<string>>> HandleAsync(
        SaveTappableChallengeCommand command,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var validation = TappableChallengeValidator.Validate(command);
        List<string> errors = [.. validation.Errors];
        ChallengeUtils.ValidateCatalogReferences(command.ObjectiveTarget, command.Rewards, staticData, "Tappable challenge", errors);

        if (errors.Count > 0)
        {
            return TypedResults.BadRequest(string.Join("\n", errors));
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenge = new ChallengeDefinitionEF
        {
            Id = Guid.CreateVersion7(),
            SeasonId = null,
            Category = ChallengeCategoryEF.Activity,
            Duration = ChallengeDurationEF.PersonalContinuous,
            Type = ChallengeTypeEF.Regular,
            CategoryKey = command.Category.Trim().ToLowerInvariant(),
            Rarity = ChallengeUtils.MapRarityToDb(command.Rarity),
            Weight = command.Weight,
            IsEnabled = command.IsEnabled,
            ParentId = null,
            PrerequisiteIds = [],
            PrerequisiteLogicalCondition = LogicalConditionEF.And,
            Order = 0,
            TotalThreshold = command.TotalThreshold,
            ObjectiveType = SeasonUtils.MapObjectiveTypeToDb(command.ObjectiveType),
            ObjectiveTarget = command.ObjectiveTarget == Guid.Empty ? null : command.ObjectiveTarget,
            ObjectiveMetadata = string.IsNullOrWhiteSpace(command.ObjectiveMetadata) ? null : command.ObjectiveMetadata.Trim(),
            IsFinalSeasonChallenge = false,
            Rewards = SeasonUtils.MapRewardsToDb(command.Rewards),
        };

        earthDb.Challenges.Add(challenge);

        await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, challenge.Id, command.Translations, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        var dtos = await ChallengeUtils.ToTappableDtosAsync(earthDb, [challenge], cancellationToken);
        return TypedResults.Ok(dtos[0]);
    }
}
