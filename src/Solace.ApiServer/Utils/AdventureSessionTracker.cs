using System.Collections.Concurrent;
using Solace.Buildplate.Model;
using Solace.StaticData;

namespace Solace.ApiServer.Utils;

internal sealed class AdventureSessionTracker
{
    public const int ChestRarityNone = 6;

    private readonly ConcurrentDictionary<Guid, AdventureSession> _sessions = [];

    public sealed class AdventureSession
    {
        public readonly Lock Gate = new();
        public bool ChestOpened { get; set; }
        public AdventureRarity? OpenedChestRarity { get; set; }
        public ConcurrentDictionary<Guid, PlayerAdventureLedger> Players { get; } = [];
    }

    public sealed class PlayerAdventureLedger
    {
        public bool HasDied { get; set; }
        public StagedChestRewards? PendingChestRewards { get; set; }
        public ConcurrentDictionary<Guid, int> MobsKilled { get; } = [];
        public int MobsKilledXp { get; set; }
        public readonly Lock MobKillGate = new();
    }

    public sealed record StagedChestRewards(
        AdventureRarity ChestRarity,
        int Xp,
        int Rubies,
        Dictionary<Guid, int> Items,
        int BoostBonusXp = 0
    )
    {
        public Rewards ToRewards()
        {
            var rewards = new Rewards();
            if (Xp > 0)
            {
                rewards.AddExperiencePoints(Xp);
            }

            if (Rubies > 0)
            {
                rewards.AddRubies(Rubies);
            }

            foreach (var (itemId, count) in Items)
            {
                if (count > 0)
                {
                    rewards.AddItem(itemId, count);
                }
            }

            return rewards;
        }
    }

    public AdventureSession GetOrCreateSession(Guid instanceId)
        => _sessions.GetOrAdd(instanceId, static _ => new AdventureSession());

    public PlayerAdventureLedger GetOrCreateLedger(Guid instanceId, Guid playerId)
        => GetOrCreateSession(instanceId).Players.GetOrAdd(playerId, static _ => new PlayerAdventureLedger());

    public void MarkPlayerDead(Guid instanceId, Guid playerId)
        => GetOrCreateLedger(instanceId, playerId).HasDied = true;

    public void RecordMobKill(Guid instanceId, Guid playerId, Guid mobItemId, int encounterXp)
    {
        var ledger = GetOrCreateLedger(instanceId, playerId);
        ledger.MobsKilled.AddOrUpdate(mobItemId, 1, static (_, existing) => existing + 1);
        if (encounterXp > 0)
        {
            lock (ledger.MobKillGate)
            {
                ledger.MobsKilledXp += encounterXp;
            }
        }
    }

    public bool TryGetSession(Guid instanceId, out AdventureSession? session)
        => _sessions.TryGetValue(instanceId, out session);

    public void RemoveSession(Guid instanceId)
        => _sessions.TryRemove(instanceId, out _);

    public static int ToWireChestRarity(AdventureRarity? rarity)
        => rarity switch
        {
            AdventureRarity.COMMON => 0,
            AdventureRarity.UNCOMMON => 1,
            AdventureRarity.RARE => 2,
            AdventureRarity.EPIC => 3,
            AdventureRarity.LEGENDARY => 4,
            AdventureRarity.OOBE => 5,
            _ => ChestRarityNone,
        };

    public static StagedChestRewards RollChestLoot(AdventureRarity chestRarity, AdventureLootTables lootTables, Catalog catalog, int adventureXpPercentBonus)
    {
        var table = lootTables.GetTable(chestRarity);
        var items = new Dictionary<Guid, int>();

        if (table is null)
        {
            var fallbackXp = ApplyXpBonus(100, adventureXpPercentBonus);
            return new StagedChestRewards(chestRarity, fallbackXp, 1, items, fallbackXp - 100);
        }

        var baseXp = table.MaxXp > table.MinXp
            ? Random.Shared.Next(table.MinXp, table.MaxXp + 1)
            : table.MinXp;
        var xp = ApplyXpBonus(baseXp, adventureXpPercentBonus);
        var boostBonusXp = int.Max(0, xp - baseXp);

        var rubies = table.MaxRubies > table.MinRubies
            ? Random.Shared.Next(table.MinRubies, table.MaxRubies + 1)
            : table.MinRubies;

        foreach (var pool in table.ItemPools)
        {
            if (pool.Entries.Length is 0 || pool.Rolls <= 0)
            {
                continue;
            }

            var totalWeight = pool.Entries.Sum(entry => int.Max(1, entry.Weight));
            for (var rollIdx = 0; rollIdx < pool.Rolls; rollIdx++)
            {
                var roll = Random.Shared.Next(0, totalWeight);
                var cumulative = 0;
                foreach (var entry in pool.Entries)
                {
                    cumulative += int.Max(1, entry.Weight);
                    if (roll < cumulative)
                    {
                        var count = entry.MaxCount > entry.MinCount
                            ? Random.Shared.Next(entry.MinCount, entry.MaxCount + 1)
                            : entry.MinCount;
                        if (count > 0)
                        {
                            items[entry.ItemId] = items.GetValueOrDefault(entry.ItemId) + count;
                        }

                        break;
                    }
                }
            }
        }

        if (table.CrystalDropChance > 0 && table.CrystalWeights is { Count: > 0, } && Random.Shared.NextDouble() < table.CrystalDropChance)
        {
            var crystalRarity = PickWeightedRarity(table.CrystalWeights);
            var crystalItemId = FindCrystalItemId(catalog, crystalRarity);
            if (crystalItemId is not null)
            {
                items[crystalItemId.Value] = items.GetValueOrDefault(crystalItemId.Value) + 1;
            }
        }

        return new StagedChestRewards(chestRarity, xp, rubies, items, boostBonusXp);
    }

    private static int ApplyXpBonus(int baseXp, int percentBonus)
        => percentBonus > 0 ? baseXp * (100 + percentBonus) / 100 : baseXp;

    private static AdventureRarity PickWeightedRarity(Dictionary<string, int> weights)
    {
        var parsed = new List<(AdventureRarity Rarity, int Weight)>();
        var total = 0;
        foreach (var (key, value) in weights)
        {
            if (value > 0 && Enum.TryParse<AdventureRarity>(key, ignoreCase: true, out var rarity))
            {
                parsed.Add((rarity, value));
                total += value;
            }
        }

        if (parsed.Count is 0 || total <= 0)
        {
            return AdventureRarity.COMMON;
        }

        var roll = Random.Shared.Next(0, total);
        var cumulative = 0;
        foreach (var (rarity, weight) in parsed)
        {
            cumulative += weight;
            if (roll < cumulative)
            {
                return rarity;
            }
        }

        return parsed[^1].Rarity;
    }

    private static Guid? FindCrystalItemId(Catalog catalog, AdventureRarity rarity)
    {
        var targetItemRarity = rarity switch
        {
            AdventureRarity.COMMON => Catalog.ItemsCatalogR.ItemRarity.COMMON,
            AdventureRarity.UNCOMMON => Catalog.ItemsCatalogR.ItemRarity.UNCOMMON,
            AdventureRarity.RARE => Catalog.ItemsCatalogR.ItemRarity.RARE,
            AdventureRarity.EPIC => Catalog.ItemsCatalogR.ItemRarity.EPIC,
            AdventureRarity.LEGENDARY => Catalog.ItemsCatalogR.ItemRarity.LEGENDARY,
            AdventureRarity.OOBE => Catalog.ItemsCatalogR.ItemRarity.OOBE,
            _ => Catalog.ItemsCatalogR.ItemRarity.COMMON,
        };

        foreach (var item in catalog.ItemsCatalog.Items)
        {
            if (item.Type is Catalog.ItemsCatalogR.ItemType.ADVENTURE_SCROLL && item.Rarity == targetItemRarity)
            {
                return item.Id;
            }
        }

        return null;
    }
}
