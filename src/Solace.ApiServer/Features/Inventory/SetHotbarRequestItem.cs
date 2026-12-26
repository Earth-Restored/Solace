namespace Solace.ApiServer.Features.Inventory;

internal sealed record SetHotbarRequestItem(
    Guid Id,
    int Count,
    Guid? InstanceId
);
