using System.ComponentModel;
using System.Text.Json.Serialization;

namespace Solace.TappablesGenerator;

internal sealed record Encounter(
    Guid Id,
    float Lat,
    float Lon,
    DateTimeOffset SpawnTime,
    TimeSpan ValidFor,
    string Icon,
    Encounter.RarityE Rarity,
    string EncounterBuildplateId,
    Buildplate.Model.AdventureEncounterType EncounterType = Buildplate.Model.AdventureEncounterType.SHORT_8X8_HOSTILE
)
{
    [JsonConverter(typeof(JsonStringEnumConverter<RarityE>))]
    internal enum RarityE
    {
        COMMON,
        UNCOMMON,
        RARE,
        EPIC,
        LEGENDARY,
    }
}

#pragma warning disable MA0048 // File name must match type name
internal static class EncounterRarityExtensions
#pragma warning restore MA0048 // File name must match type name
{
    extension(Encounter.RarityE)
    {
        public static Encounter.RarityE FromStaticData(Buildplate.Model.AdventureRarity rarity)
            => rarity switch
            {
                Buildplate.Model.AdventureRarity.COMMON or Buildplate.Model.AdventureRarity.OOBE => Encounter.RarityE.COMMON,
                Buildplate.Model.AdventureRarity.UNCOMMON => Encounter.RarityE.UNCOMMON,
                Buildplate.Model.AdventureRarity.RARE => Encounter.RarityE.RARE,
                Buildplate.Model.AdventureRarity.EPIC => Encounter.RarityE.EPIC,
                Buildplate.Model.AdventureRarity.LEGENDARY => Encounter.RarityE.LEGENDARY,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(Buildplate.Model.AdventureRarity)),
            };
    }
}