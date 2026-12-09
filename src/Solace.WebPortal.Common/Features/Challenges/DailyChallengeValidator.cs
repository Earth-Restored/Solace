using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public static class DailyChallengeValidator
{
    public static readonly IReadOnlyList<string> ValidCategories = ["building", "collection", "completion", "progression"];

    public sealed record ValidationResult(IReadOnlyList<string> Errors)
    {
        public bool IsValid => Errors.Count is 0;
    }

    public static ValidationResult Validate(SaveDailyChallengeCommand command)
    {
        List<string> errors = [];
        ValidateCommonFields(
            command.Category,
            command.TotalThreshold,
            command.ObjectiveType,
            command.Weight,
            command.Translations,
            command.Rewards,
            "Daily challenge rewards",
            errors);

        return new ValidationResult(errors);
    }

    internal static void ValidateCommonFields(string? category, int totalThreshold, ChallengeObjectiveTypeDto objectiveType, int weight, IReadOnlyDictionary<string, JournalChallengeTranslationDto> translations, SeasonRewardsDto? rewards, string rewardsLabel, List<string> errors)
    {
        var trimmedCategory = category?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedCategory) || !ValidCategories.Contains(trimmedCategory, StringComparer.OrdinalIgnoreCase))
        {
            errors.Add($"Category must be one of: {string.Join(", ", ValidCategories)}.");
        }

        if (totalThreshold < 1)
        {
            errors.Add("Threshold must be at least 1.");
        }

        if (weight < 1)
        {
            errors.Add("Weight must be at least 1.");
        }

        if (!Enum.IsDefined(objectiveType) || objectiveType is ChallengeObjectiveTypeDto.SeasonCapstone or ChallengeObjectiveTypeDto.SignIn)
        {
            errors.Add("Objective type is not valid for this challenge.");
        }

        ValidateTranslations(translations, totalThreshold, requireDescriptions: true, labelPrefix: string.Empty, errors);

        SeasonValidator.ValidateRewards(rewards, rewardsLabel, requireAtLeastOne: true, errors.Add);
    }

    internal static void ValidateTranslations(IReadOnlyDictionary<string, JournalChallengeTranslationDto> translations, int totalThreshold, bool requireDescriptions, string labelPrefix, List<string> errors)
    {
        if (!translations.TryGetValue("en_US", out var defaultTranslation))
        {
            errors.Add($"{labelPrefix}en_US translation is required.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(defaultTranslation.Title))
            {
                errors.Add($"{labelPrefix}Title (en_US) is required.");
            }

            if (requireDescriptions && string.IsNullOrWhiteSpace(defaultTranslation.Description))
            {
                errors.Add($"{labelPrefix}Single description (en_US) is required.");
            }

            if (requireDescriptions && totalThreshold > 1 && string.IsNullOrWhiteSpace(defaultTranslation.DescriptionMultiple))
            {
                errors.Add($"{labelPrefix}Threshold is {totalThreshold} (> 1) and requires an en_US multiple description (using %d).");
            }
        }

        foreach (var (language, translation) in translations)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                errors.Add($"{labelPrefix}Translation language code cannot be empty.");
                continue;
            }

            if (SeasonValidator.ContainsNewline(translation.Title))
            {
                errors.Add($"{labelPrefix}Title ({language}) cannot contain line breaks.");
            }

            if (SeasonValidator.ContainsNewline(translation.Description))
            {
                errors.Add($"{labelPrefix}Single description ({language}) cannot contain line breaks.");
            }

            if (SeasonValidator.ContainsNewline(translation.DescriptionMultiple))
            {
                errors.Add($"{labelPrefix}Multiple description ({language}) cannot contain line breaks.");
            }

            if (!string.IsNullOrWhiteSpace(translation.DescriptionMultiple)
                && SeasonValidator.ValidatePrintfSingleInt(translation.DescriptionMultiple) is { } formatError)
            {
                errors.Add($"{labelPrefix}Multiple description ({language}) {formatError}");
            }
        }
    }
}
