namespace Solace.ApiServer.Features.Workshop;

internal sealed record StartRequestSmelting(
    string SessionId,
    Guid RecipeId,
    int Multiplier,
    StartRequestSmeltingItem Input,
    StartRequestSmeltingItem Fuel
);
