using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Player;
using Solace.EventBus.Client;
using Solace.WebPortal.Common;

namespace Solace.WebPortal.Features.Challenges.Journal;

[Handler]
[MapDelete("journal/{challengeId:guid}")]
[MapGroup<ChallengesGroup>]
[Authorize(Policy = Permissions.EditSeasonsAndChallenges)]
public static partial class DeleteJournalChallenge
{
    public sealed record Command([property: FromRoute] Guid ChallengeId);

    private static async ValueTask<Results<Ok, NotFound>> HandleAsync(
        Command command,
        EarthDbContext earthDb,
        EventBusClient eventBus,
        CancellationToken cancellationToken
    )
    {
        await using var transaction = await earthDb.Database.BeginTransactionAsync(cancellationToken);

        var challenge = await earthDb.Challenges
            .AsTracking()
            .FirstOrDefaultAsync(challenge => challenge.Id == command.ChallengeId && challenge.Type == ChallengeTypeEF.Journal, cancellationToken);

        if (challenge is null)
        {
            return TypedResults.NotFound();
        }

        var keysToRemove = new HashSet<string>(StringComparer.Ordinal);
        JournalChallengeUtils.AddTranslationKeys(keysToRemove, challenge.Id);

        var translations = await earthDb.ResourcePackTranslations
            .AsTracking()
            .Where(translation => keysToRemove.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        if (translations.Count > 0)
        {
            earthDb.ResourcePackTranslations.RemoveRange(translations);
        }

        await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .Where(token => token.ChallengeId == challenge.Id)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .Where(token => token.ChallengeId == challenge.Id)
            .ExecuteDeleteAsync(cancellationToken);

        earthDb.Challenges.Remove(challenge);

        await earthDb.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);

        return TypedResults.Ok();
    }
}
