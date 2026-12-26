using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.Workshop;

internal sealed record UtilityBlocksResponseSmelting(
    [property: JsonPropertyName("1")] Types.Workshop.SmeltingSlot Slot1,
    [property: JsonPropertyName("2")] Types.Workshop.SmeltingSlot Slot2,
    [property: JsonPropertyName("3")] Types.Workshop.SmeltingSlot Slot3
);
