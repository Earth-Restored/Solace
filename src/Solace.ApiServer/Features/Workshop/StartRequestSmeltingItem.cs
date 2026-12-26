namespace Solace.ApiServer.Features.Workshop;

internal sealed record StartRequestSmeltingItem(
    Guid ItemId,
    int Quantity,
    Guid[] ItemInstanceIds
);
