using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Text.Json;
using Solace.Buildplate.Model;

namespace Solace.StaticData;

public sealed class AdventuresConfig
{
    public const string ConfigFileName = "adventures-spawn.json";

    public int MinCount { get; }
    public int MaxCount { get; }
    public int ChancePerSpawnCycle { get; }
    public int MinSpawnDelayMs { get; }
    public int MaxSpawnDelayMs { get; }
    public int MinDurationMs { get; }
    public int MaxDurationMs { get; }
    public FrozenDictionary<AdventureRarity, int> RarityWeights { get; }

    internal AdventuresConfig(string directory)
    {
        try
        {
            var path = Path.Combine(directory, ConfigFileName);
            if (!File.Exists(path))
            {
                MinCount = 1;
                MaxCount = 3;
                ChancePerSpawnCycle = 50;
                MinSpawnDelayMs = 60_000;
                MaxSpawnDelayMs = 300_000;
                MinDurationMs = 900_000;
                MaxDurationMs = 1_800_000;
                RarityWeights = new Dictionary<AdventureRarity, int>()
                {
                    [AdventureRarity.COMMON] = 50,
                    [AdventureRarity.UNCOMMON] = 30,
                    [AdventureRarity.RARE] = 15,
                    [AdventureRarity.EPIC] = 4,
                    [AdventureRarity.LEGENDARY] = 1,
                }.ToFrozenDictionary();

                return;
            }

            using var stream = File.OpenRead(path);
            var config = JsonSerializer.Deserialize(stream, AppJsonContext.Default.AdventureSpawnConfig)
                ?? throw new StaticDataException($"Failed to deserialize '{ConfigFileName}'.");

            MinCount = int.Max(0, config.MinCount);
            MaxCount = int.Max(MinCount, config.MaxCount);
            ChancePerSpawnCycle = int.Clamp(config.ChancePerSpawnCycle, 0, 100);
            MinSpawnDelayMs = int.Max(0, config.MinSpawnDelayMs);
            MaxSpawnDelayMs = int.Max(MinSpawnDelayMs, config.MaxSpawnDelayMs);
            MinDurationMs = int.Max(1000, config.MinDurationMs);
            MaxDurationMs = int.Max(MinDurationMs, config.MaxDurationMs);

            var weights = ImmutableDictionary.CreateBuilder<AdventureRarity, int>();
            if (config.RarityWeights is not null)
            {
                foreach (var (key, value) in config.RarityWeights)
                {
                    if (Enum.TryParse<AdventureRarity>(key, ignoreCase: true, out var rarity) && value > 0)
                    {
                        weights[rarity] = value;
                    }
                }
            }

            RarityWeights = weights.ToFrozenDictionary();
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

    public static string GetDefaultMapIcon(AdventureRarity rarity)
        => rarity switch
        {
            AdventureRarity.COMMON or AdventureRarity.UNCOMMON or AdventureRarity.OOBE => "genoa:adventure_generic_map",
            AdventureRarity.RARE => "genoa:adventure_generic_map_b",
            AdventureRarity.EPIC or AdventureRarity.LEGENDARY => "genoa:adventure_generic_map_c",
            _ => "genoa:adventure_generic_map",
        };

    public sealed record AdventureSpawnConfig(
        int MinCount,
        int MaxCount,
        int ChancePerSpawnCycle,
        int MinSpawnDelayMs,
        int MaxSpawnDelayMs,
        int MinDurationMs,
        int MaxDurationMs,
        Dictionary<string, int>? RarityWeights
    );
}
