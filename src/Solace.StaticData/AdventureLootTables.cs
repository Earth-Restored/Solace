using System.Collections.Immutable;
using System.Text.Json;
using Solace.Buildplate.Model;

namespace Solace.StaticData;

public sealed class AdventureLootTables
{
    public const string FileName = "loot-tables.json";

    public ImmutableDictionary<AdventureRarity, LootTable> Tables { get; }

    internal AdventureLootTables(string dir)
    {
        try
        {
            var path = Path.Combine(dir, FileName);
            if (!File.Exists(path))
            {
                Tables = [];
                return;
            }

            using var stream = File.OpenRead(path);
            var raw = JsonSerializer.Deserialize(stream, AppJsonContext.Default.DictionaryStringLootTable)
                ?? throw new StaticDataException($"Failed to deserialize '{FileName}'.");

            var builder = ImmutableDictionary.CreateBuilder<AdventureRarity, LootTable>();
            foreach (var (key, value) in raw)
            {
                if (Enum.TryParse<AdventureRarity>(key, ignoreCase: true, out var rarity))
                {
                    builder[rarity] = value;
                }
            }

            Tables = builder.ToImmutable();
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

    public LootTable? GetTable(AdventureRarity rarity)
        => Tables.GetValueOrDefault(rarity);

    public sealed record LootTable(
        int MinXp,
        int MaxXp,
        int MinRubies,
        int MaxRubies,
        ItemPool[] ItemPools,
        double CrystalDropChance,
        Dictionary<string, int>? CrystalWeights
    );

    public sealed record ItemPool(
        int Rolls,
        ItemPoolEntry[] Entries
    );

    public sealed record ItemPoolEntry(
        Guid ItemId,
        int MinCount,
        int MaxCount,
        int Weight
    );
}
