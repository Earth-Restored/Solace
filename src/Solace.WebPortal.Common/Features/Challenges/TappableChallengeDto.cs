using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record TappableChallengeDto(
    Guid Id,
    string Category,
    ChallengeRarityDto Rarity,
    int TotalThreshold,
    ChallengeObjectiveTypeDto ObjectiveType,
    Guid? ObjectiveTarget,
    string? ObjectiveMetadata,
    int Weight,
    bool IsEnabled,
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> Translations,
    SeasonRewardsDto Rewards
);
