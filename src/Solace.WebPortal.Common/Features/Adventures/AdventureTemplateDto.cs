namespace Solace.WebPortal.Common.Features.Adventures;

public sealed record AdventureTemplateDto(
    Guid Id,
    string Name,
    AdventureRarityDto Rarity,
    AdventureEncounterTypeDto EncounterType,
    AdventureRarityDto ChestRarity,
    int Weight,
    int Size,
    int Offset,
    int BlocksPerMeter,
    bool IsNight,
    bool HasLogic,
    Guid ServerDataObjectId,
    Guid? PreviewObjectId
);
