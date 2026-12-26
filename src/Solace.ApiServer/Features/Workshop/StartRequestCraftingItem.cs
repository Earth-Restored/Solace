namespace Solace.ApiServer.Features.Workshop;

internal sealed record StartRequestCraftingItem(
    Guid ItemId,
    int Quantity,
    Guid[] ItemInstanceIds
);
