namespace Solace.ApiServer.Features.Store;

internal sealed record StoreItemInfoRequest(string Id, string StoreItemType, uint StreamVersion);
