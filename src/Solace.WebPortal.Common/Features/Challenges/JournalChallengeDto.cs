using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record JournalChallengeDto(
    Guid Id,
    string Category,
    int Order,
    int TotalThreshold,
    bool IsEnabled,
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> Translations,
    SeasonRewardsDto Rewards
);
