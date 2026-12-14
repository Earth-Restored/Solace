using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Solace.Common;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

public sealed partial class SolaceIntegrationTests
{
    [Test]
    public async Task Journal_Get_ReturnsInventoryJournalAndActivityLog(CancellationToken cancellationToken)
    {
        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var response = await client.GetAsync("/1/api/v1.1/player/journal", cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        await Assert.That(json).IsNotNull();

        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        await Assert.That(result).IsNotNull();

        var inventoryJournal = (result!["inventoryJournal"] ?? result["InventoryJournal"]) as JsonObject;
        await Assert.That(inventoryJournal).IsNotNull();

        var activityLog = (result["activityLog"] ?? result["ActivityLog"]) as JsonArray;
        await Assert.That(activityLog).IsNotNull();
    }

    [Test, NotInParallel("journal")]
    public async Task Journal_Get_SerializesAllActivityLogEntryTypes(CancellationToken cancellationToken)
    {
        var baseTime = DateTimeOffset.UtcNow;
        var testItemId = Guid.NewGuid();
        var testBoostId = Guid.NewGuid();
        var testMiniBoostId = MiniFigIdTranslator.ToGuid(UndyingEvokerMiniFigProductId);
        var testChallengeId = Guid.NewGuid();

        await using (var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString))
        {
            await earthDb.ActivityLogs
                .Where(entry => entry.ProfileId == _fixture.ProfileId)
                .ExecuteDeleteAsync(cancellationToken);

            Rewards CreateSampleRewards()
            {
                return new() { ExperiencePoints = 10, Rubies = 5, Items = new Dictionary<Guid, int> { [testItemId] = 2 } };
            }

            earthDb.ActivityLogs.AddRange(
                new TappableEntryEF(_fixture.ProfileId, baseTime.AddSeconds(1), CreateSampleRewards()),
                new LevelUpEntryEF(_fixture.ProfileId, baseTime.AddSeconds(2), 5),
                new CraftingCompletedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(3), CreateSampleRewards()),
                new SmeltingCompletedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(4), CreateSampleRewards()),
                new AdventurePlayedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(5), CreateSampleRewards(), "PlayerAdventure"),
                new PlayerDiedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(6)),
                new ChallengeCompletedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(7), CreateSampleRewards(), testChallengeId, ChallengeDurationEF.Season, 1, true),
                new JournalItemUnlockedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(8), testItemId),
                new CollectionGoalCompletedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(9), CreateSampleRewards()),
                new BoostActivatedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(10), testBoostId),
                new BoostMiniActivatedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(11), testMiniBoostId),
                new AdventureCrystalActivatedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(12)),
                new BuildplateSharedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(13)),
                new SharedBuildplateViewedEntryEF(_fixture.ProfileId, baseTime.AddSeconds(14))
            );

            await earthDb.SaveChangesAsync(cancellationToken);
        }

        using var client = await CreateAuthenticatedApiClientAsync(cancellationToken);
        using var response = await client.GetAsync("/1/api/v1.1/player/journal", cancellationToken);

        await Assert.That(response).IsOk();

        var json = await response.Content.ReadFromJsonAsync<JsonObject>(cancellationToken);
        var result = (json!["result"] ?? json["Result"]) as JsonObject;
        var activityLog = (result!["activityLog"] ?? result["ActivityLog"]) as JsonArray;
        await Assert.That(activityLog).IsNotNull();

        var entriesByScenario = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
        foreach (var node in activityLog!)
        {
            if (node is JsonObject obj)
            {
                var scenario = (obj["scenario"] ?? obj["Scenario"])?.GetValue<string>();
                if (scenario is not null)
                {
                    entriesByScenario[scenario] = obj;
                }
            }
        }

        string[] expectedScenarios =
        [
            "TappableCollected",
            "LevelUp",
            "CraftingJobCompleted",
            "SmeltingJobCompleted",
            "AdventurePlayed",
            "PlayerDied",
            "ChallengeCompleted",
            "JournalContentCollected",
            "CollectionGoalCompleted",
            "BoostActivated",
            "BoostMiniActivated",
            "AdventureCrystalActivated",
            "BuildplateShared",
            "SharedBuildplateViewed",
        ];

        foreach (var scenario in expectedScenarios)
        {
            await Assert.That(entriesByScenario.ContainsKey(scenario)).IsTrue();
        }

        var adventureProps = (entriesByScenario["AdventurePlayed"]["properties"] ?? entriesByScenario["AdventurePlayed"]["Properties"]) as JsonObject;
        await Assert.That(adventureProps?["gameplayMode"]?.GetValue<string>()).IsEqualTo("PlayerAdventure");

        var miniBoostProps = (entriesByScenario["BoostMiniActivated"]["properties"] ?? entriesByScenario["BoostMiniActivated"]["Properties"]) as JsonObject;
        await Assert.That(miniBoostProps?["boostId"]?.GetValue<string>()).IsEqualTo(testMiniBoostId.ToString());

        var challengeProps = (entriesByScenario["ChallengeCompleted"]["properties"] ?? entriesByScenario["ChallengeCompleted"]["Properties"]) as JsonObject;
        await Assert.That(challengeProps?["duration"]?.GetValue<string>()).IsEqualTo("Season");
        await Assert.That(challengeProps?["referenceId"]?.GetValue<string>()).IsEqualTo(testChallengeId.ToString());
        await Assert.That(challengeProps?["order"]?.GetValue<string>()).IsEqualTo("1");
        await Assert.That(challengeProps?["isFinalSeasonChallenge"]?.GetValue<string>()).IsEqualTo("1");
    }
}