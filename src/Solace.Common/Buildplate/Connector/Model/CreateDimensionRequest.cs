#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Connector.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed record CreateDimensionRequest(
    Guid InstanceId,
    string ServerDataBase64,
    bool Survival,
    bool Night,
    bool SaveEnabled,
    InventoryType InventoryType,
    CreateDimensionRequest.AdventureDimensionConfig? AdventureConfig = null
)
{
    public sealed record AdventureDimensionConfig(
        Guid? AdventureId,
        string? Rarity,
        string? ChestRarity,
        string? AdventureLogicJson,
        long? ShutdownTimeEpochMs
    );
}
