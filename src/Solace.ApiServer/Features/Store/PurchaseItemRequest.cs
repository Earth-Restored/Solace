namespace Solace.ApiServer.Features.Store;

internal sealed record PurchaseItemRequest(
    int ExpectedPurchasePrice,
    Guid ItemId
);
