namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record SaveDailyLoginConfigCommand(
    IReadOnlyDictionary<string, JournalChallengeTranslationDto> RootTranslations,
    IReadOnlyList<DailyLoginRewardDayDto> Days
);
