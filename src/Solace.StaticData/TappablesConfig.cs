using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;

namespace Solace.StaticData;

public sealed class TappablesConfig
{
    public const string ConfigFileName = "tappables-spawn.json";

    public readonly ImmutableArray<TappableConfig> Tappables;
    public FrozenDictionary<TappableCategory, ImmutableArray<TappableConfig>> ByCategory { get; }

    public int MinCount { get; }
    public int MaxCount { get; }
    public int MaxActivePerTile { get; }
    public int ChancePerSpawnCycle { get; }
    public int MinSpawnDelayMs { get; }
    public int MaxSpawnDelayMs { get; }
    public int MinDurationMs { get; }
    public int MaxDurationMs { get; }
    public int RubyDropChance { get; }
    public FrozenDictionary<TappableCategory, int> CategoryWeights { get; }
    public FrozenDictionary<string, int> TappableWeights { get; }

    internal TappablesConfig(string dir)
    {
        try
        {
            var tappables = ImmutableArray.CreateBuilder<TappableConfig>();
            foreach (var file in Directory.EnumerateFiles(dir))
            {
                if (Path.GetExtension(file) != ".json")
                {
                    continue;
                }

                if (string.Equals(Path.GetFileName(file), ConfigFileName, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                using (var stream = File.OpenRead(file))
                {
                    var tappable = JsonSerializer.Deserialize(stream, AppJsonContext.Default.TappableConfig);

                    Debug.Assert(tappable is not null);

                    tappables.Add(tappable);
                }
            }

            Tappables = tappables.DrainToImmutable();

            foreach (var tappableConfig in Tappables)
            {
                foreach (var dropSet in tappableConfig.DropSets)
                {
                    foreach (var itemId in dropSet.Items)
                    {
                        if (!tappableConfig.ItemCounts.ContainsKey(itemId))
                        {
                            throw new StaticDataException($"Tappable config {tappableConfig.Icon} has no item count for item {itemId}");
                        }
                    }
                }
            }

            ByCategory = Tappables
                .GroupBy(static tappable => GetCategory(tappable.Icon))
                .ToFrozenDictionary(static group => group.Key, static group => group.ToImmutableArray());

            var spawnConfigPath = Path.Combine(dir, ConfigFileName);
            if (!File.Exists(spawnConfigPath))
            {
                MinCount = 1;
                MaxCount = 3;
                MaxActivePerTile = 0;
                ChancePerSpawnCycle = 100;
                MinSpawnDelayMs = 60_000;
                MaxSpawnDelayMs = 120_000;
                MinDurationMs = 120_000;
                MaxDurationMs = 300_000;
                RubyDropChance = 100;
                CategoryWeights = [];
                TappableWeights = [];
                return;
            }

            using var configStream = File.OpenRead(spawnConfigPath);
            var config = JsonSerializer.Deserialize(configStream, AppJsonContext.Default.TappableSpawnConfig)
                ?? throw new StaticDataException($"Failed to deserialize '{ConfigFileName}'.");

            MinCount = int.Max(0, config.MinCount);
            MaxCount = int.Max(MinCount, config.MaxCount);
            MaxActivePerTile = int.Max(0, config.MaxActivePerTile);
            ChancePerSpawnCycle = int.Clamp(config.ChancePerSpawnCycle, 0, 100);
            MinSpawnDelayMs = int.Max(0, config.MinSpawnDelayMs);
            MaxSpawnDelayMs = int.Max(MinSpawnDelayMs, config.MaxSpawnDelayMs);
            MinDurationMs = int.Max(1000, config.MinDurationMs);
            MaxDurationMs = int.Max(MinDurationMs, config.MaxDurationMs);
            RubyDropChance = int.Clamp(config.RubyDropChance, 0, 100);

            var categoryWeights = ImmutableDictionary.CreateBuilder<TappableCategory, int>();
            if (config.CategoryWeights is not null)
            {
                foreach (var (key, value) in config.CategoryWeights)
                {
                    if (value > 0 && TryParseCategory(key, out var category))
                    {
                        categoryWeights[category] = value;
                    }
                }
            }

            CategoryWeights = categoryWeights.ToFrozenDictionary();

            var tappableWeights = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (config.TappableWeights is not null)
            {
                foreach (var (key, value) in config.TappableWeights)
                {
                    if (!string.IsNullOrWhiteSpace(key) && value > 0)
                    {
                        tappableWeights[key] = value;
                    }
                }
            }

            TappableWeights = tappableWeights.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
        }
        catch (StaticDataException)
        {
            throw;
        }
        catch (Exception exception)
        {
            throw new StaticDataException(null, exception);
        }
    }

    public static TappableCategory GetCategory(string icon)
    {
        var name = icon.AsSpan();
        var colonIndex = name.IndexOf(':');
        if (colonIndex >= 0)
        {
            name = name[(colonIndex + 1)..];
        }

        if (name.StartsWith("tree_", StringComparison.OrdinalIgnoreCase))
        {
            return TappableCategory.Tree;
        }

        if (name.StartsWith("stone_", StringComparison.OrdinalIgnoreCase))
        {
            return TappableCategory.Stone;
        }

        if (name.StartsWith("grass_", StringComparison.OrdinalIgnoreCase))
        {
            return TappableCategory.Grass;
        }

        if (name.StartsWith("chest", StringComparison.OrdinalIgnoreCase))
        {
            return TappableCategory.Chest;
        }

        if (name.StartsWith("chicken_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("cow_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("pig_", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("sheep_", StringComparison.OrdinalIgnoreCase))
        {
            return TappableCategory.Animal;
        }

        return TappableCategory.Other;
    }

    private static bool TryParseCategory(string key, out TappableCategory category)
    {
        if (Enum.TryParse(key, ignoreCase: true, out category))
        {
            return true;
        }

        if (key.EndsWith('s') && Enum.TryParse(key[..^1], ignoreCase: true, out category))
        {
            return true;
        }

        category = default;
        return false;
    }

    public sealed record TappableSpawnConfig(
        int MinCount,
        int MaxCount,
        int MaxActivePerTile,
        int ChancePerSpawnCycle,
        int MinSpawnDelayMs,
        int MaxSpawnDelayMs,
        int MinDurationMs,
        int MaxDurationMs,
        int RubyDropChance,
        Dictionary<string, int>? CategoryWeights,
        Dictionary<string, int>? TappableWeights
    );

    public sealed record TappableConfig(
        string Icon,
        TappableConfig.TappableDropSet[] DropSets,
        Dictionary<Guid, TappableConfig.ItemCount> ItemCounts
    )
    {
        public sealed record TappableDropSet(
            Guid[] Items,
            int Chance
        );

        public sealed record ItemCount(
            int Min,
            int Max
        );
    }
}
