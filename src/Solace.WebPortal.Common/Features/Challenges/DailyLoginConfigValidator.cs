using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public static class DailyLoginConfigValidator
{
    public static readonly Guid CommonAdventureCrystalId = Guid.Parse("4f16a053-4929-263a-c91a-29663e29df76");

    public sealed record ValidationResult(IReadOnlyList<string> Errors)
    {
        public bool IsValid => Errors.Count is 0;
    }

    public static ValidationResult Validate(SaveDailyLoginConfigCommand command)
    {
        List<string> errors = [];

        DailyChallengeValidator.ValidateTranslations(
            command.RootTranslations,
            totalThreshold: 7,
            requireDescriptions: false,
            labelPrefix: "Root: ",
            errors);

        if (command.Days is null || command.Days.Count != 7)
        {
            errors.Add("Daily Login configuration must contain exactly 7 days (Day 1 through Day 7).");
            return new ValidationResult(errors);
        }

        var seenDays = new HashSet<int>();
        foreach (var day in command.Days)
        {
            if (day.Day is < 1 or > 7)
            {
                errors.Add($"Invalid day number {day.Day}; must be between 1 and 7.");
                continue;
            }

            if (!seenDays.Add(day.Day))
            {
                errors.Add($"Duplicate Day {day.Day} entry.");
                continue;
            }

            var labelPrefix = $"Day {day.Day}: ";

            DailyChallengeValidator.ValidateTranslations(
                day.Translations,
                totalThreshold: 1,
                requireDescriptions: false,
                labelPrefix: labelPrefix,
                errors);

            SeasonValidator.ValidateRewards(day.Rewards, $"Day {day.Day} rewards", requireAtLeastOne: false, message => errors.Add(message));

            var nonCrystalRewardCount = CountNonCrystalRewards(day.Rewards);
            var minRequired = day.Day == 7 ? 2 : 1;
            if (nonCrystalRewardCount < minRequired)
            {
                errors.Add(day.Day is 7
                    ? "Day 7 must have at least 2 non-crystal rewards."
                    : $"Day {day.Day} must have at least 1 non-crystal reward.");
            }
        }

        for (var dayNumber = 1; dayNumber <= 7; dayNumber++)
        {
            if (!seenDays.Contains(dayNumber))
            {
                errors.Add($"Missing Day {dayNumber}.");
            }
        }

        return new ValidationResult(errors);
    }

    public static int CountNonCrystalRewards(SeasonRewardsDto? rewards)
    {
        if (rewards is null)
        {
            return 0;
        }

        var count = 0;
        if (rewards.Rubies > 0)
        {
            count++;
        }

        if (rewards.ExperiencePoints > 0)
        {
            count++;
        }

        foreach (var item in rewards.Items)
        {
            if (item.Amount > 0 && item.Id != CommonAdventureCrystalId)
            {
                count++;
            }
        }

        count += rewards.Buildplates.Count;
        count += rewards.PersonaItems.Count;

        return count;
    }
}
