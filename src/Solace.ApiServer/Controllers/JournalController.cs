using System.Globalization;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Solace.ApiServer.Types.Challenges;
using Solace.ApiServer.Utils;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Player;
using Microsoft.EntityFrameworkCore;
using Solace.ApiServer.Types.Journal;

namespace Solace.ApiServer.Controllers;

[Authorize]
[ApiVersion("1.1")]
[Route("1/api/v{version:apiVersion}/player/journal")]
internal sealed class JournalController : SolaceControllerBase
{
    private readonly EarthDbContext _earthDb;

    public JournalController(EarthDbContext earthDB)
    {
        _earthDb = earthDB;
    }

    [HttpGet]
    public async Task<Results<Ok<EarthApiResponse<JournalRecord>>, BadRequest>> Get(CancellationToken cancellationToken)
    {
        if (!TryGetProfileId(out var accountId))
        {
            return TypedResults.BadRequest();
        }

        var journalEnties = _earthDb.JournalEntries
            .AsNoTracking()
            .Where(entry => entry.ProfileId == accountId)
            .Select(entry => new { entry.ItemId, entry.FirstSeen, entry.LastSeen, entry.AmountCollected, })
            .AsAsyncEnumerable()
            .WithCancellation(cancellationToken);

        var activityLogEntries = _earthDb.ActivityLogs
            .AsNoTracking()
            .Where(entry => entry.ProfileId == accountId)
            .AsAsyncEnumerable();

        Dictionary<Guid, Types.Journal.JournalRecord.InventoryJournalEntry> inventoryJournal = [];
        await foreach (var itemJournalEntry in journalEnties)
        {
            inventoryJournal[itemJournalEntry.ItemId] = new Types.Journal.JournalRecord.InventoryJournalEntry(
                TimeFormatter.FormatTime(itemJournalEntry.FirstSeen),
                TimeFormatter.FormatTime(itemJournalEntry.LastSeen),
                itemJournalEntry.AmountCollected
            );
        }

        var activityLog = await activityLogEntries.Select(ActivityLogEntryToApiResponse).ToArrayAsync(cancellationToken);
        Array.Reverse(activityLog);

        return TypedResults.Ok(new EarthApiResponse<JournalRecord>(new(inventoryJournal, activityLog)));
    }

    private static Types.Journal.JournalRecord.ActivityLogEntry ActivityLogEntryToApiResponse(ActivityLogEntryEF entry)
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
                {
                    properties["boostId"] = boostActivated.ItemId.ToString();
                }

                break;
            case BoostMiniActivatedEntryEF boostMiniActivated:
                {
                    properties["boostId"] = boostMiniActivated.ItemId.ToString();
                }

                break;
            case AdventurePlayedEntryEF adventurePlayed:
                {
                    if (!string.IsNullOrEmpty(adventurePlayed.GameplayMode))
                    {
                        properties["gameplayMode"] = adventurePlayed.GameplayMode;
                    }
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

        return new Types.Journal.JournalRecord.ActivityLogEntry(
            Types.Journal.JournalRecord.ActivityLogEntryType.FromDb(entry),
            TimeFormatter.FormatTime(entry.Timestamp),
            rewards.ToApiResponse(),
            properties
        );
    }
}
