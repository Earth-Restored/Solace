using System.Text.Json.Serialization;

namespace Solace.Db.Earth.Models.Common;

[JsonConverter(typeof(JsonStringEnumConverter<RarityEF>))]
public enum RarityEF
{
    Common = 1,
    Uncommon = 2,
    Rare = 3,
    Epic = 4,
    Legendary = 5,
}
