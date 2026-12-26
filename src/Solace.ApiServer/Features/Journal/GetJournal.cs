using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Types.Journal;
using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth;
using System.Globalization;

namespace Solace.ApiServer.Features.Journal;

[Handler]
[MapGet("player/journal")]
[MapGroup<ApiV1Group>]
internal static partial class GetJournal
{
    internal readonly record struct Query(HttpContext HttpContext);

    private static async ValueTask<Results<Ok<EarthApiResponse<JournalRecord>>, BadRequest>> HandleAsync(
        [AsParameters] Query query,
        EarthDbContext earthDb,
        CancellationToken cancellationToken)
    {
        if (!query.HttpContext.TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var journalEntries = earthDb.JournalEntries
            .AsNoTracking()
            .Where(entry => entry.ProfileId == accountId)
            .Select(entry => new { entry.ItemId, entry.FirstSeen, entry.LastSeen, entry.AmountCollected, })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);

        var activityLogEntries = earthDb.ActivityLogs
            .AsNoTracking()
            .Where(entry => entry.ProfileId == accountId)
            .AsAsyncEnumerable();

        Dictionary<Guid, JournalRecord.InventoryJournalEntry> inventoryJournal = [];
        await foreach (var itemJournalEntry in journalEntries)
        {
            inventoryJournal[itemJournalEntry.ItemId] = new JournalRecord.InventoryJournalEntry(
                TimeFormatter.FormatTime(itemJournalEntry.FirstSeen),
                TimeFormatter.FormatTime(itemJournalEntry.LastSeen),
                itemJournalEntry.AmountCollected
            );
        }

        var activityLog = await activityLogEntries.Select(ActivityLogEntryToApiResponse).ToArrayAsync(cancellationToken);
        Array.Reverse(activityLog);

        return TypedResults.Ok(new EarthApiResponse<JournalRecord>(new(inventoryJournal, activityLog)));
    }

    private static JournalRecord.ActivityLogEntry ActivityLogEntryToApiResponse(ActivityLogEntryEF entry)
    {
        var rewards = entry switch
        {
            LevelUpEntryEF levelUp => new Rewards().SetLevel(levelUp.Level),
            TappableEntryEF tappable => Rewards.FromDBRewardsModel(tappable.Rewards),
            JournalItemUnlockedEntryEF journalItemUnlocked => new Rewards().AddItem(journalItemUnlocked.ItemId, 0),
            CraftingCompletedEntryEF craftingCompleted => Rewards.FromDBRewardsModel(craftingCompleted.Rewards),
            SmeltingCompletedEntryEF smeltingCompleted => Rewards.FromDBRewardsModel(smeltingCompleted.Rewards),
            BoostActivatedEntryEF => new Rewards(),
            ChallengeCompletedEntryEF challengeCompleted => Rewards.FromDBRewardsModel(challengeCompleted.Rewards),
            AdventurePlayedEntryEF adventurePlayed => Rewards.FromDBRewardsModel(adventurePlayed.Rewards),
            PlayerDiedEntryEF => new Rewards(),
            CollectionGoalCompletedEntryEF collectionGoalCompleted => Rewards.FromDBRewardsModel(collectionGoalCompleted.Rewards),
            BoostMiniActivatedEntryEF => new Rewards(),
            AdventureCrystalActivatedEntryEF => new Rewards(),
            BuildplateSharedEntryEF => new Rewards(),
            SharedBuildplateViewedEntryEF => new Rewards(),
            _ => throw new InvalidDataException($"Unknown ActivityLog.Entry '{entry?.GetType()?.ToString() ?? "null"}'"),
        };

        Dictionary<string, string> properties = [with(StringComparer.Ordinal)];
        switch (entry)
        {
            case BoostActivatedEntryEF boostActivated:
                properties["boostId"] = boostActivated.ItemId.ToString();
                break;
            case BoostMiniActivatedEntryEF boostMiniActivated:
                properties["boostId"] = boostMiniActivated.ItemId.ToString();
                break;
            case AdventurePlayedEntryEF adventurePlayed:
                if (!string.IsNullOrEmpty(adventurePlayed.GameplayMode))
                {
                    properties["gameplayMode"] = adventurePlayed.GameplayMode;
                }

                break;
            case ChallengeCompletedEntryEF challengeCompleted:
                var duration = ChallengeDuration.FromDb(challengeCompleted.Duration);
                properties["duration"] = duration.ToString();
                properties["referenceId"] = challengeCompleted.ChallengeId.ToString();
                if (challengeCompleted.Order is not null)
                {
                    properties["order"] = challengeCompleted.Order.Value.ToString(CultureInfo.InvariantCulture);
                }

                if (challengeCompleted.IsFinalSeasonChallenge is true)
                {
                    properties["isFinalSeasonChallenge"] = "1";
                }

                break;
        }

        return new JournalRecord.ActivityLogEntry(
            JournalRecord.ActivityLogEntryType.FromDb(entry),
            TimeFormatter.FormatTime(entry.Timestamp),
            rewards.ToApiResponse(),
            properties
        );
    }
}
