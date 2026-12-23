using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

[JsonConverter(typeof(JsonStringEnumConverter<AdventureEncounterType>))]
public enum AdventureEncounterType
{
#pragma warning disable CA1707 // Identifiers should not contain underscores
    [JsonStringEnumMemberName("None")] NONE,
    [JsonStringEnumMemberName("Short4X4Peaceful")] SHORT_4X4_PEACEFUL,
    [JsonStringEnumMemberName("Short4X4Hostile")] SHORT_4X4_HOSTILE,
    [JsonStringEnumMemberName("Short8X8Peaceful")] SHORT_8X8_PEACEFUL,
    [JsonStringEnumMemberName("Short8X8Hostile")] SHORT_8X8_HOSTILE,
    [JsonStringEnumMemberName("Short16X16Peaceful")] SHORT_16X16_PEACEFUL,
    [JsonStringEnumMemberName("Short16X16Hostile")] SHORT_16X16_HOSTILE,
    [JsonStringEnumMemberName("Tall4X4Peaceful")] TALL_4X4_PEACEFUL,
    [JsonStringEnumMemberName("Tall4X4Hostile")] TALL_4X4_HOSTILE,
    [JsonStringEnumMemberName("Tall8X8Peaceful")] TALL_8X8_PEACEFUL,
    [JsonStringEnumMemberName("Tall8X8Hostile")] TALL_8X8_HOSTILE,
    [JsonStringEnumMemberName("Tall16X16Peaceful")] TALL_16X16_PEACEFUL,
    [JsonStringEnumMemberName("Tall16X16Hostile")] TALL_16X16_HOSTILE,
#pragma warning restore CA1707 // Identifiers should not contain underscores
}
