using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.Workshop;

internal sealed record UtilityBlocksResponseCrafting(
    [property: JsonPropertyName("1")] Types.Workshop.CraftingSlot Slot1,
    [property: JsonPropertyName("2")] Types.Workshop.CraftingSlot Slot2,
    [property: JsonPropertyName("3")] Types.Workshop.CraftingSlot Slot3
);
