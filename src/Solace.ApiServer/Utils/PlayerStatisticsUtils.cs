using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.StaticData;

namespace Solace.ApiServer.Utils;

internal static class PlayerStatisticsUtils
{
    public static (long BlocksCollected, long MobsCollected) CountCollectedBlocksAndMobs(
        IEnumerable<KeyValuePair<Guid, int>> items,
        Catalog.ItemsCatalogR itemsCatalog)
    {
        long blocksCollected = 0;
        long mobsCollected = 0;

        foreach (var (itemId, count) in items)
        {
            if (count <= 0)
            {
                continue;
            }

            var catalogItem = itemsCatalog.GetItem(itemId);
            if (catalogItem is null)
            {
                continue;
            }

            switch (catalogItem.Type)
            {
                case Catalog.ItemsCatalogR.ItemType.BLOCK:
                case Catalog.ItemsCatalogR.ItemType.ENVIRONMENT_BLOCK:
                    blocksCollected += count;
                    break;
                case Catalog.ItemsCatalogR.ItemType.MOB:
                    mobsCollected += count;
                    break;
            }
        }

        return (blocksCollected, mobsCollected);
    }

    public static async Task IncrementAsync(
        EarthDbContext earthDb,
        Guid profileId,
        long blocksPlaced = 0,
        long blocksCollected = 0,
        long deaths = 0,
        long itemsCrafted = 0,
        long itemsSmelted = 0,
        long toolsBroken = 0,
        long mobsKilled = 0,
        long buildplateSeconds = 0,
        long sharedBuildplateViews = 0,
        long adventuresPlayed = 0,
        long tappablesCollected = 0,
        long mobsCollected = 0,
        long challengesCompleted = 0,
        CancellationToken cancellationToken = default)
    {
        if (blocksPlaced <= 0
            && blocksCollected <= 0
            && deaths <= 0
            && itemsCrafted <= 0
            && itemsSmelted <= 0
            && toolsBroken <= 0
            && mobsKilled <= 0
            && buildplateSeconds <= 0
            && sharedBuildplateViews <= 0
            && adventuresPlayed <= 0
            && tappablesCollected <= 0
            && mobsCollected <= 0
            && challengesCompleted <= 0)
        {
            return;
        }

        var blocksPlacedDelta = long.Max(0, blocksPlaced);
        var blocksCollectedDelta = long.Max(0, blocksCollected);
        var deathsDelta = long.Max(0, deaths);
        var itemsCraftedDelta = long.Max(0, itemsCrafted);
        var itemsSmeltedDelta = long.Max(0, itemsSmelted);
        var toolsBrokenDelta = long.Max(0, toolsBroken);
        var mobsKilledDelta = long.Max(0, mobsKilled);
        var buildplateSecondsDelta = long.Max(0, buildplateSeconds);
        var sharedBuildplateViewsDelta = long.Max(0, sharedBuildplateViews);
        var adventuresPlayedDelta = long.Max(0, adventuresPlayed);
        var tappablesCollectedDelta = long.Max(0, tappablesCollected);
        var mobsCollectedDelta = long.Max(0, mobsCollected);
        var challengesCompletedDelta = long.Max(0, challengesCompleted);

        var updated = await ExecuteIncrementAsync(
            earthDb,
            profileId,
            blocksPlacedDelta,
            blocksCollectedDelta,
            deathsDelta,
            itemsCraftedDelta,
            itemsSmeltedDelta,
            toolsBrokenDelta,
            mobsKilledDelta,
            buildplateSecondsDelta,
            sharedBuildplateViewsDelta,
            adventuresPlayedDelta,
            tappablesCollectedDelta,
            mobsCollectedDelta,
            challengesCompletedDelta,
            cancellationToken);
        if (updated > 0)
        {
            return;
        }

        // row missing
        await earthDb.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO "PlayerStatistics" (
                "Id",
                "BlocksPlaced",
                "BlocksCollected",
                "Deaths",
                "ItemsCrafted",
                "ItemsSmelted",
                "ToolsBroken",
                "MobsKilled",
                "BuildplateSeconds",
                "SharedBuildplateViews",
                "AdventuresPlayed",
                "TappablesCollected",
                "MobsCollected",
                "ChallengesCompleted"
            )
            VALUES (
                {profileId},
                {blocksPlacedDelta},
                {blocksCollectedDelta},
                {deathsDelta},
                {itemsCraftedDelta},
                {itemsSmeltedDelta},
                {toolsBrokenDelta},
                {mobsKilledDelta},
                {buildplateSecondsDelta},
                {sharedBuildplateViewsDelta},
                {adventuresPlayedDelta},
                {tappablesCollectedDelta},
                {mobsCollectedDelta},
                {challengesCompletedDelta}
            )
            ON CONFLICT ("Id") DO UPDATE SET
                "BlocksPlaced" = "PlayerStatistics"."BlocksPlaced" + EXCLUDED."BlocksPlaced",
                "BlocksCollected" = "PlayerStatistics"."BlocksCollected" + EXCLUDED."BlocksCollected",
                "Deaths" = "PlayerStatistics"."Deaths" + EXCLUDED."Deaths",
                "ItemsCrafted" = "PlayerStatistics"."ItemsCrafted" + EXCLUDED."ItemsCrafted",
                "ItemsSmelted" = "PlayerStatistics"."ItemsSmelted" + EXCLUDED."ItemsSmelted",
                "ToolsBroken" = "PlayerStatistics"."ToolsBroken" + EXCLUDED."ToolsBroken",
                "MobsKilled" = "PlayerStatistics"."MobsKilled" + EXCLUDED."MobsKilled",
                "BuildplateSeconds" = "PlayerStatistics"."BuildplateSeconds" + EXCLUDED."BuildplateSeconds",
                "SharedBuildplateViews" = "PlayerStatistics"."SharedBuildplateViews" + EXCLUDED."SharedBuildplateViews",
                "AdventuresPlayed" = "PlayerStatistics"."AdventuresPlayed" + EXCLUDED."AdventuresPlayed",
                "TappablesCollected" = "PlayerStatistics"."TappablesCollected" + EXCLUDED."TappablesCollected",
                "MobsCollected" = "PlayerStatistics"."MobsCollected" + EXCLUDED."MobsCollected",
                "ChallengesCompleted" = "PlayerStatistics"."ChallengesCompleted" + EXCLUDED."ChallengesCompleted"
            """,
            cancellationToken);
    }

    private static Task<int> ExecuteIncrementAsync(
        EarthDbContext earthDb,
        Guid profileId,
        long blocksPlacedDelta,
        long blocksCollectedDelta,
        long deathsDelta,
        long itemsCraftedDelta,
        long itemsSmeltedDelta,
        long toolsBrokenDelta,
        long mobsKilledDelta,
        long buildplateSecondsDelta,
        long sharedBuildplateViewsDelta,
        long adventuresPlayedDelta,
        long tappablesCollectedDelta,
        long mobsCollectedDelta,
        long challengesCompletedDelta,
        CancellationToken cancellationToken)
        => earthDb.PlayerStatistics
            .Where(statistics => statistics.Id == profileId)
            .ExecuteUpdateAsync(setters =>
            {
                if (blocksPlacedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.BlocksPlaced, statistics => statistics.BlocksPlaced + blocksPlacedDelta);
                }

                if (blocksCollectedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.BlocksCollected, statistics => statistics.BlocksCollected + blocksCollectedDelta);
                }

                if (deathsDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.Deaths, statistics => statistics.Deaths + deathsDelta);
                }

                if (itemsCraftedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.ItemsCrafted, statistics => statistics.ItemsCrafted + itemsCraftedDelta);
                }

                if (itemsSmeltedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.ItemsSmelted, statistics => statistics.ItemsSmelted + itemsSmeltedDelta);
                }

                if (toolsBrokenDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.ToolsBroken, statistics => statistics.ToolsBroken + toolsBrokenDelta);
                }

                if (mobsKilledDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.MobsKilled, statistics => statistics.MobsKilled + mobsKilledDelta);
                }

                if (buildplateSecondsDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.BuildplateSeconds, statistics => statistics.BuildplateSeconds + buildplateSecondsDelta);
                }

                if (sharedBuildplateViewsDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.SharedBuildplateViews, statistics => statistics.SharedBuildplateViews + sharedBuildplateViewsDelta);
                }

                if (adventuresPlayedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.AdventuresPlayed, statistics => statistics.AdventuresPlayed + adventuresPlayedDelta);
                }

                if (tappablesCollectedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.TappablesCollected, statistics => statistics.TappablesCollected + tappablesCollectedDelta);
                }

                if (mobsCollectedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.MobsCollected, statistics => statistics.MobsCollected + mobsCollectedDelta);
                }

                if (challengesCompletedDelta > 0)
                {
                    setters.SetProperty(statistics => statistics.ChallengesCompleted, statistics => statistics.ChallengesCompleted + challengesCompletedDelta);
                }
            }, cancellationToken);
}
