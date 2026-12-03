namespace Solace.WebPortal.Common.Features.Challenges;

public sealed record ChallengesVersionInfo(
    Version? CurrentVersion,
    Version AvailableVersion
);
