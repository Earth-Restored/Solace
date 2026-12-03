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
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges.Journal;

[Handler]
[MapPut("journal/{challengeId:guid}")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class UpdateJournalChallenge
{
    public sealed record Request(
        [property: FromRoute] Guid ChallengeId,
        [property: FromBody] SaveJournalChallengeCommand Body
    );

    private static async ValueTask<Results<Ok<JournalChallengeDto>, NotFound, BadRequest<string>>> HandleAsync(
        Request request,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        StaticDataProvider staticData,
        CancellationToken cancellationToken
    )
    {
        var command = request.Body;
        var (validationError, canonicalCategory) = JournalChallengeUtils.ValidateSaveCommand(command, staticData);
        if (validationError is not null || canonicalCategory is null)
        {
            return TypedResults.BadRequest(validationError ?? "Invalid journal category.");
        }

        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenge = await earthDb.Challenges
            .AsTracking()
            .FirstOrDefaultAsync(challenge => challenge.Id == request.ChallengeId && challenge.Type == ChallengeTypeEF.Journal, cancellationToken);

        if (challenge is null)
        {
            return TypedResults.NotFound();
        }

        challenge.CategoryKey = canonicalCategory;
        challenge.Order = command.Order;
        challenge.TotalThreshold = command.TotalThreshold;
        challenge.IsEnabled = command.IsEnabled;
        challenge.ObjectiveTarget = staticData.Catalog.ItemJournalGroupsCatalog.GetGroupId(canonicalCategory);
        challenge.Rewards = SeasonUtils.MapRewardsToDb(command.Rewards);

        await JournalChallengeUtils.ReplaceTranslationsAsync(earthDb, challenge.Id, command.Translations, cancellationToken);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        var dto = await JournalChallengeUtils.ToDtoAsync(earthDb, challenge, cancellationToken);
        return TypedResults.Ok(dto);
    }
}
