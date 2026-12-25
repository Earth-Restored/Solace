using Solace.WebPortal.Common.Features.Adventures;

namespace Solace.WebPortal.Common.Features.Buildplates;

public sealed record BuildplateTemplateAdventureInfoDto(
    AdventureRarityDto Rarity,
    AdventureEncounterTypeDto EncounterType,
    AdventureRarityDto ChestRarity,
    int Weight,
    bool HasLogic
);
