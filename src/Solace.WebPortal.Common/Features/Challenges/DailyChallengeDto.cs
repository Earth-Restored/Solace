using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record DailyChallengeDto(
    Guid Id,
    string Category,
    int TotalThreshold,
    ChallengeObjectiveTypeDto ObjectiveType,
    Guid? ObjectiveTarget,
    string? ObjectiveMetadata,
    int Weight,
    bool IsEnabled,
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> Translations,
    SeasonRewardsDto Rewards
);
