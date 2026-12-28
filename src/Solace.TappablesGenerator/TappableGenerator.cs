using Microsoft.Extensions.Logging;
using Solace.Common.Utils;
using Solace.StaticData;

namespace Solace.TappablesGenerator;

internal sealed partial class TappableGenerator
{
    private readonly StaticDataProvider _staticData;
    private readonly TappablesConfig _config;
    private readonly TimeSpan _minDelay;
    private readonly TimeSpan _maxDelay;
    private readonly TimeSpan _minDuration;
    private readonly TimeSpan _maxDuration;

    public TappableGenerator(StaticDataProvider staticData, ILogger<TappableGenerator> logger)
    {
        _staticData = staticData;
        _config = _staticData.TappablesConfig;

        if (_config.Tappables.Length is 0)
        {
            LogNoTappableConfigsProvided(logger);
        }

        _minDelay = TimeSpan.FromMilliseconds(_config.MinSpawnDelayMs);
        _maxDelay = TimeSpan.FromMilliseconds(_config.MaxSpawnDelayMs);
        _minDuration = TimeSpan.FromMilliseconds(_config.MinDurationMs);
        _maxDuration = TimeSpan.FromMilliseconds(_config.MaxDurationMs);
    }

    public TimeSpan GetMaxTappableLifetime()
        => _maxDelay + _maxDuration + TimeSpan.FromSeconds(30);

    public IEnumerable<Tappable> GenerateTappables(int tileX, int tileY, DateTimeOffset currentTime, bool immediateSpawn = false, int existingCount = 0)
    {
        if (_config.Tappables.Length is 0)
        {
            return [];
        }

        if (_config.MaxActivePerTile > 0 && existingCount >= _config.MaxActivePerTile)
        {
            return [];
        }

        if (_config.ChancePerSpawnCycle < 100 && Random.Shared.Next(0, 100) >= _config.ChancePerSpawnCycle)
        {
            return [];
        }

        var count = Random.Shared.Next(_config.MinCount, _config.MaxCount + 1);
        if (_config.MaxActivePerTile > 0)
        {
            count = int.Min(count, _config.MaxActivePerTile - existingCount);
        }

        if (count <= 0)
        {
            return [];
        }

        var tappables = new List<Tappable>(count);
        Span<float> tileBounds = stackalloc float[4];
        for (; count > 0; count--)
        {
            var tappableConfig = PickWeightedTappable();
            if (tappableConfig is null)
            {
                break;
            }

            var spawnDelay = immediateSpawn
                ? TimeSpan.Zero
                : TimeSpan.FromTicks(Random.Shared.NextInt64(_minDelay.Ticks, _maxDelay.Ticks + 1));
            var duration = TimeSpan.FromTicks(Random.Shared.NextInt64(_minDuration.Ticks, _maxDuration.Ticks + 1));

            GetTileBounds(tileX, tileY, tileBounds);
            var lat = Random.Shared.NextSingle(tileBounds[1], tileBounds[0]);
            var lon = Random.Shared.NextSingle(tileBounds[2], tileBounds[3]);

            var dropSetIndex = Random.Shared.Next(0, tappableConfig.DropSets.Sum(dropSet => dropSet.Chance));
            TappablesConfig.TappableConfig.TappableDropSet? dropSet = null;

            foreach (var dropSet1 in tappableConfig.DropSets)
            {
                dropSet = dropSet1;
                dropSetIndex -= dropSet1.Chance;
                if (dropSetIndex <= 0)
                {
                    break;
                }
            }

            if (dropSet is null)
            {
                throw new InvalidOperationException();
            }

            var items = new List<TappableItem>(dropSet.Items.Length);

            foreach (var itemId in dropSet.Items)
            {
                var itemCount = tappableConfig.ItemCounts[itemId];
                items.Add(new TappableItem(itemId, Random.Shared.Next(itemCount.Min, itemCount.Max + 1)));
            }

            var rarity = TappableRarity.FromStaticData(items.Max(item => _staticData.Catalog.ItemsCatalog.GetItem(item.Id)!.Rarity));

            var tappable = new Tappable(
                Guid.CreateVersion7(),
                lat,
                lon,
                currentTime + spawnDelay,
                duration,
                tappableConfig.Icon,
                rarity,
                [.. items]
            );

            tappables.Add(tappable);
        }

        return tappables;
    }

    private TappablesConfig.TappableConfig? PickWeightedTappable()
    {
        var availableCategories = new List<(TappableCategory Category, int Weight)>();
        var totalCategoryWeight = 0;

        foreach (var (category, weight) in _config.CategoryWeights)
        {
            if (weight > 0 && _config.ByCategory.TryGetValue(category, out var pool) && !pool.IsEmpty)
            {
                availableCategories.Add((category, weight));
                totalCategoryWeight += weight;
            }
        }

        if (availableCategories.Count is 0 || totalCategoryWeight <= 0)
        {
            return PickWeightedFromPool(_config.Tappables);
        }

        var roll = Random.Shared.Next(0, totalCategoryWeight);
        var chosenCategory = availableCategories[0].Category;
        var cumulative = 0;
        foreach (var (category, weight) in availableCategories)
        {
            cumulative += weight;
            if (roll < cumulative)
            {
                chosenCategory = category;
                break;
            }
        }

        return PickWeightedFromPool(_config.ByCategory[chosenCategory]);
    }

    private TappablesConfig.TappableConfig? PickWeightedFromPool(IReadOnlyList<TappablesConfig.TappableConfig> pool)
    {
        if (pool.Count is 0)
        {
            return null;
        }

        if (_config.TappableWeights.Count is 0)
        {
            return pool[Random.Shared.Next(0, pool.Count)];
        }

        var totalWeight = 0;
        for (var i = 0; i < pool.Count; i++)
        {
            totalWeight += GetTappableWeight(pool[i].Icon);
        }

        var roll = Random.Shared.Next(0, totalWeight);
        var cumulative = 0;
        for (var i = 0; i < pool.Count; i++)
        {
            cumulative += GetTappableWeight(pool[i].Icon);
            if (roll < cumulative)
            {
                return pool[i];
            }
        }

        return pool[^1];
    }

    private int GetTappableWeight(string icon)
    {
        if (_config.TappableWeights.TryGetValue(icon, out var weight))
        {
            return int.Max(1, weight);
        }

        var colonIndex = icon.IndexOf(':');
        if (colonIndex >= 0 && _config.TappableWeights.TryGetValue(icon[(colonIndex + 1)..], out weight))
        {
            return int.Max(1, weight);
        }

        return 1;
    }

    private static void GetTileBounds(int tileX, int tileY, Span<float> dest)
    {
        dest[0] = YToLat((float)tileY / (1 << 16));
        dest[1] = YToLat((float)(tileY + 1) / (1 << 16));
        dest[2] = XToLon((float)tileX / (1 << 16));
        dest[3] = XToLon((float)(tileX + 1) / (1 << 16));
    }

    private static float XToLon(float x)
        => (float)double.RadiansToDegrees((x * 2.0d - 1.0d) * double.Pi);

    private static float YToLat(float y)
        => (float)double.RadiansToDegrees(double.Atan(double.Sinh((1.0d - y * 2.0d) * double.Pi)));

    [LoggerMessage(Level = LogLevel.Warning, Message = "No tappable configs provided")]
    private static partial void LogNoTappableConfigsProvided(ILogger logger);
}
