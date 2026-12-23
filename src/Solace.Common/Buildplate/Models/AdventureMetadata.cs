using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed record AdventureMetadata(
    [property: JsonPropertyName("rarity")] AdventureRarity Rarity,
    [property: JsonPropertyName("encounterType")] AdventureEncounterType EncounterType,
    [property: JsonPropertyName("weight")] int Weight = 10,
    [property: JsonPropertyName("blocksPerMeter")] int BlocksPerMeter = 1,
    [property: JsonPropertyName("chestRarity")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AdventureRarity? ChestRarity = null,
    [property: JsonPropertyName("mapIcon")] [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MapIcon = null
);
