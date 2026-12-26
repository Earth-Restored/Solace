namespace Solace.ApiServer.Features.Workshop;

internal sealed record UtilityBlocksResponse(
    UtilityBlocksResponseCrafting Crafting,
    UtilityBlocksResponseSmelting Smelting
);
