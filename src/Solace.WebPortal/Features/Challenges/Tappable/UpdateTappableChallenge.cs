using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
[MapPut("tappable/{challengeId:guid}")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class UpdateTappableChallenge
{
    public sealed record Request(
        [property: FromRoute] Guid ChallengeId,
        [property: FromBody] SaveTappableChallengeCommand Body
    );

    private static async ValueTask<Results<Ok<TappableChallengeDto>, NotFound, BadRequest<string>>> HandleAsync(
        Request request,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var command = request.Body;
        var validation = TappableChallengeValidator.Validate(command);
        List<string> errors = [.. validation.Errors];
        ChallengeUtils.ValidateCatalogReferences(command.ObjectiveTarget, command.Rewards, staticData, "Tappable challenge", errors);

        if (errors.Count > 0)
        {
            return TypedResults.BadRequest(string.Join("\n", errors));
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenge = await earthDb.Challenges
            .AsTracking()
            .FirstOrDefaultAsync(challenge => challenge.Id == request.ChallengeId && challenge.Duration == ChallengeDurationEF.PersonalContinuous, cancellationToken);

        if (challenge is null)
        {
            return TypedResults.NotFound();
        }

        challenge.CategoryKey = command.Category.Trim().ToLowerInvariant();
        challenge.Rarity = ChallengeUtils.MapRarityToDb(command.Rarity);
        challenge.TotalThreshold = command.TotalThreshold;
        challenge.ObjectiveType = SeasonUtils.MapObjectiveTypeToDb(command.ObjectiveType);
        challenge.ObjectiveTarget = command.ObjectiveTarget == Guid.Empty ? null : command.ObjectiveTarget;
        challenge.ObjectiveMetadata = string.IsNullOrWhiteSpace(command.ObjectiveMetadata) ? null : command.ObjectiveMetadata.Trim();
        challenge.Weight = command.Weight;
        challenge.IsEnabled = command.IsEnabled;
        challenge.Rewards = SeasonUtils.MapRewardsToDb(command.Rewards);

        await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, challenge.Id, command.Translations, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        var dtos = await ChallengeUtils.ToTappableDtosAsync(earthDb, [challenge], cancellationToken);
        return TypedResults.Ok(dtos[0]);
    }
}
