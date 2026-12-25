#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Connector.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed record PlayerDisconnectedResponse(
    long? BuildplatesStreamVersion = null,
    long? ChallengesStreamVersion = null,
    long? ProfilesStreamVersion = null,
    long? CraftingStreamVersion = null,
    long? InventoryStreamVersion = null,
    long? SmeltingStreamVersion = null,
    long? TokensStreamVersion = null,
    PlayerDisconnectedResponse.RewardSummaryItem[]? RewardSummary = null,
    Dictionary<Guid, int>? CollectedItems = null,
    PlayerDisconnectedResponse.ChestRewardItem[]? AdventureChestRewards = null,
    int AdventureChestRarity = 6,
    Guid[]? RewardedTokens = null,
    string[]? BrokenBlocks = null,
    bool HasDied = false,
    int MobsKilledXp = 0,
    int BoostBonusXp = 0
)
{
    public sealed record RewardSummaryItem(
        int Type,
        int Amount,
        Guid ItemUuid
    );

    public sealed record ChestRewardItem(
        Guid ItemUuid,
        int Count
    );
}
