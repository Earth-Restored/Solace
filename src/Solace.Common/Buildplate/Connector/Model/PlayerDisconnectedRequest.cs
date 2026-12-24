#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Connector.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed record PlayerDisconnectedRequest(
     Guid PlayerId,
     InventoryResponse? BackpackContents,
     float Health = 20.0f,
     bool HasDied = false
);
