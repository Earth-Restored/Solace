using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record DailyLoginRewardDayDto(
    Guid Id,
    int Day,
    bool IncludeDailyCrystal,
    SeasonRewardsDto Rewards,
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> Translations
);
