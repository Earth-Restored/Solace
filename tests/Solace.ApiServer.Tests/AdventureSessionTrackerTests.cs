using Solace.ApiServer.Utils;
using Solace.Buildplate.Model;
using Solace.StaticData;

namespace Solace.ApiServer.Tests;

public sealed class AdventureSessionTrackerTests
{
    private static string FindRepoStaticDataDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "staticdata");
            if (Directory.Exists(Path.Combine(candidate, "catalog")))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository staticdata directory.");
    }

    [Test]
    public async Task Tracker_TracksMobKillsDeathAndSessionRemoval()
    {
        var tracker = new AdventureSessionTracker();
        var instanceId = Guid.NewGuid();
        var playerId = Guid.NewGuid();
        var zombieId = Guid.NewGuid();

        tracker.RecordMobKill(instanceId, playerId, zombieId, 25);
        tracker.RecordMobKill(instanceId, playerId, zombieId, 25);
        tracker.MarkPlayerDead(instanceId, playerId);

        await Assert.That(tracker.TryGetSession(instanceId, out var session)).IsTrue();
        var ledger = session!.Players[playerId];
        await Assert.That(ledger.MobsKilled[zombieId]).IsEqualTo(2);
        await Assert.That(ledger.MobsKilledXp).IsEqualTo(50);
        await Assert.That(ledger.HasDied).IsTrue();

        tracker.RemoveSession(instanceId);
        await Assert.That(tracker.TryGetSession(instanceId, out _)).IsFalse();
    }

    [Test]
    public async Task ToWireChestRarity_MapsAllValues()
    {
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.COMMON)).IsEqualTo(0);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.UNCOMMON)).IsEqualTo(1);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.RARE)).IsEqualTo(2);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.EPIC)).IsEqualTo(3);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.LEGENDARY)).IsEqualTo(4);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(AdventureRarity.OOBE)).IsEqualTo(5);
        await Assert.That(AdventureSessionTracker.ToWireChestRarity(null)).IsEqualTo(AdventureSessionTracker.ChestRarityNone);
    }

    [Test]
    public async Task RollChestLoot_AppliesXpBoostBonusAndBuildsRewards()
    {
        var provider = new StaticDataProvider(FindRepoStaticDataDir());

        var staged = AdventureSessionTracker.RollChestLoot(
            AdventureRarity.COMMON,
            provider.AdventureLootTables,
            provider.Catalog,
            adventureXpPercentBonus: 50);

        await Assert.That(staged.ChestRarity).IsEqualTo(AdventureRarity.COMMON);
        await Assert.That(staged.Xp).IsGreaterThan(0);
        await Assert.That(staged.BoostBonusXp).IsGreaterThan(0);

        var rewards = staged.ToRewards().ToDBRewardsModel();
        await Assert.That(rewards.ExperiencePoints).IsEqualTo(staged.Xp);
        await Assert.That(rewards.Rubies).IsEqualTo(staged.Rubies);
    }
}
