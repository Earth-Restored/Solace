namespace Solace.WebPortal.Common.Features.Adventures;

public sealed record UpdateAdventureCommand(
    Guid Id,
    string Name,
    AdventureRarityDto Rarity,
    AdventureEncounterTypeDto EncounterType,
    AdventureRarityDto ChestRarity,
    int Weight,
    int BlocksPerMeter,
    bool IsNight
);
