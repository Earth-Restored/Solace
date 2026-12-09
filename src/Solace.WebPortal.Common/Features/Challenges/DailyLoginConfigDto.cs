namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record DailyLoginConfigDto(
    Guid RootId,
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> RootTranslations,
    IReadOnlyList<DailyLoginRewardDayDto> Days
);
