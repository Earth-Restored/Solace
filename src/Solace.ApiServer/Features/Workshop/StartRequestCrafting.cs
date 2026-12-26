namespace Solace.ApiServer.Features.Workshop;

internal sealed record StartRequestCrafting(
    string SessionId,
    Guid RecipeId,
    int Multiplier,
    StartRequestCraftingItem[] Ingredients
);
