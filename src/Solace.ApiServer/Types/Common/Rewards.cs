namespace Solace.ApiServer.Types.Common;

internal sealed record Rewards(
    int? Rubies,
    int? ExperiencePoints,
    int? Level,
    RewardsItem[] Inventory,
    Guid[] Buildplates,
    RewardsChallenge[] Challenges,
    Guid[] PersonaItems,
    RewardsUtilityBlock[] UtilityBlocks
);
