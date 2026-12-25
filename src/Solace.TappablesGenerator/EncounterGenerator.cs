using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Solace.Buildplate.Model;
using Solace.Common.Utils;
using Solace.StaticData;

namespace Solace.TappablesGenerator;

internal sealed partial class EncounterGenerator
{
    private readonly StaticDataProvider _staticData;
    private readonly AdventuresConfig _config;
    private readonly TimeSpan _minDelay;
    private readonly TimeSpan _maxDelay;
    private readonly TimeSpan _minDuration;
    private readonly TimeSpan _maxDuration;

    public int MinCount => _config.MinCount;
    public int MaxCount => _config.MaxCount;

    public EncounterGenerator(StaticDataProvider staticData, ILogger<EncounterGenerator> logger)
    {
        _staticData = staticData;
        _config = _staticData.AdventuresConfig;

        if (_staticData.StaticAdventures.Adventures.IsEmpty)
        {
            LogNoEncounterConfigsProvided(logger);
        }

        _minDelay = TimeSpan.FromMilliseconds(_config.MinSpawnDelayMs);
        _maxDelay = TimeSpan.FromMilliseconds(_config.MaxSpawnDelayMs);
        _minDuration = TimeSpan.FromMilliseconds(_config.MinDurationMs);
        _maxDuration = TimeSpan.FromMilliseconds(_config.MaxDurationMs);
    }

    public TimeSpan GetMaxEncounterLifetime()
        => _maxDelay + _maxDuration + TimeSpan.FromSeconds(30);

    public IEnumerable<Encounter> GenerateEncounters(int tileX, int tileY, DateTimeOffset currentTime, bool immediateSpawn = false, int existingCount = 0)
    {
        if (_staticData.StaticAdventures.Adventures.IsEmpty || existingCount >= _config.MaxCount)
        {
            return [];
        }

        List<Encounter> encounters = [];
        var mustSpawn = existingCount < _config.MinCount;
        var shouldSpawn = mustSpawn || Random.Shared.Next(0, 100) < _config.ChancePerSpawnCycle;
        if (shouldSpawn)
        {
            var adventure = PickWeightedAdventure();
            if (adventure is null)
            {
                return [];
            }

            var spawnDelay = immediateSpawn
                ? TimeSpan.Zero
                : TimeSpan.FromTicks(Random.Shared.NextInt64(_minDelay.Ticks, _maxDelay.Ticks + 1));

            var duration = TimeSpan.FromTicks(Random.Shared.NextInt64(_minDuration.Ticks, _maxDuration.Ticks + 1));

            Span<float> tileBounds = stackalloc float[4];
            GetTileBounds(tileX, tileY, tileBounds);
            var lat = Random.Shared.NextSingle(tileBounds[1], tileBounds[0]);
            var lon = Random.Shared.NextSingle(tileBounds[2], tileBounds[3]);

            var encounter = new Encounter(
                Guid.CreateVersion7(),
                lat,
                lon,
                currentTime + spawnDelay,
                duration,
                adventure.MapIcon,
                Encounter.RarityE.FromStaticData(adventure.Rarity),
                adventure.Id.ToString(),
                adventure.EncounterType
            );

            encounters.Add(encounter);
        }

        return encounters;
    }

    private StaticAdventures.StaticAdventure? PickWeightedAdventure()
    {
        // only consider rarities that have at least one adventure loaded
        var availableRarities = new List<(AdventureRarity Rarity, int Weight)>();
        var totalRarityWeight = 0;

        foreach (var (rarity, weight) in _config.RarityWeights)
        {
            if (weight > 0 && _staticData.StaticAdventures.ByRarity.TryGetValue(rarity, out var pool) && !pool.IsEmpty)
            {
                availableRarities.Add((rarity, weight));
                totalRarityWeight += weight;
            }
        }

        if (availableRarities.Count is 0 || totalRarityWeight <= 0)
        {
            // fallback: pick weighted across all non-OOBE adventures (or all if only OOBE exists)
            var fallbackPool = _staticData.StaticAdventures.Adventures.Where(adventure => adventure.Rarity is not AdventureRarity.OOBE).ToArray();
            if (fallbackPool.Length is 0)
            {
                fallbackPool = [.. _staticData.StaticAdventures.Adventures];
            }

            return PickWeightedFromPool(fallbackPool);
        }

        var roll = Random.Shared.Next(0, totalRarityWeight);
        var chosenRarity = availableRarities[0].Rarity;
        var cumulative = 0;
        foreach (var (rarity, weight) in availableRarities)
        {
            cumulative += weight;
            if (roll < cumulative)
            {
                chosenRarity = rarity;
                break;
            }
        }

        var rarityPool = _staticData.StaticAdventures.ByRarity[chosenRarity];
        return PickWeightedFromPool(rarityPool);
    }

    private static StaticAdventures.StaticAdventure? PickWeightedFromPool(IReadOnlyList<StaticAdventures.StaticAdventure> pool)
    {
        if (pool.Count is 0)
        {
            return null;
        }

        var totalWeight = 0;
        for (var i = 0; i < pool.Count; i++)
        {
            totalWeight += int.Max(1, pool[i].Weight);
        }

        var roll = Random.Shared.Next(0, totalWeight);
        var cumulative = 0;
        for (var i = 0; i < pool.Count; i++)
        {
            cumulative += int.Max(1, pool[i].Weight);
            if (roll < cumulative)
            {
                return pool[i];
            }
        }

        return pool[^1];
    }

    private static void GetTileBounds(int tileX, int tileY, Span<float> dest)
    {
        Debug.Assert(dest.Length >= 4);

        dest[0] = YToLat((float)tileY / (1 << 16));
        dest[1] = YToLat((float)(tileY + 1) / (1 << 16));
        dest[2] = XToLon((float)tileX / (1 << 16));
        dest[3] = XToLon((float)(tileX + 1) / (1 << 16));
    }

    private static float XToLon(float x)
        => (x * 2.0f - 1.0f) * float.Pi * (180f / float.Pi);

    private static float YToLat(float y)
        => float.Atan(float.Sinh((1.0f - y * 2.0f) * float.Pi)) * (180f / float.Pi);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No adventure worlds provided in staticdata/adventures")]
    private static partial void LogNoEncounterConfigsProvided(ILogger logger);
}