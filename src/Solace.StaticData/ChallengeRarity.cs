using System.Text.Json.Serialization;

namespace Solace.StaticData;

[JsonConverter(typeof(JsonStringEnumConverter<ChallengeRarity>))]
public enum ChallengeRarity
{
    Common = 1,
    Uncommon = 2,
    Rare = 3,
    Epic = 4,
    Legendary = 5,
}
