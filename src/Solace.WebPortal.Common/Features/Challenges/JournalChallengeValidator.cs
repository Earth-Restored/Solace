using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Features.Challenges;

public static class JournalChallengeValidator
{
    public sealed record ValidationResult(IReadOnlyList<string> Errors)
    {
        public bool IsValid => Errors.Count is 0;
    }

    public static ValidationResult Validate(SaveJournalChallengeCommand command, int? maxItemsInCategory = null)
    {
        List<string> errors = [];

        if (string.IsNullOrWhiteSpace(command.Category))
        {
            errors.Add("Journal category is required.");
        }

        if (command.Order < 0)
        {
            errors.Add("Order must be 0 or greater.");
        }

        if (command.TotalThreshold < 1)
        {
            errors.Add("Threshold must be at least 1.");
        }
        else if (maxItemsInCategory is > 0 && command.TotalThreshold > maxItemsInCategory.Value)
        {
            errors.Add($"Threshold ({command.TotalThreshold}) exceeds the number of items in category '{command.Category}' ({maxItemsInCategory.Value}).");
        }

        if (!command.Translations.TryGetValue("en_US", out var defaultTranslation))
        {
            errors.Add("en_US translation is required (Title and Description).");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(defaultTranslation.Title))
            {
                errors.Add("Title (en_US) is required.");
            }

            if (string.IsNullOrWhiteSpace(defaultTranslation.Description))
            {
                errors.Add("Single description (en_US) is required.");
            }

            if (command.TotalThreshold > 1 && string.IsNullOrWhiteSpace(defaultTranslation.DescriptionMultiple))
            {
                errors.Add($"Threshold is {command.TotalThreshold} (> 1) and requires an en_US multiple description (using %d).");
            }
        }

        foreach (var (language, translation) in command.Translations)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                errors.Add("Translation language code cannot be empty.");
                continue;
            }

            if (SeasonValidator.ContainsNewline(translation.Title))
            {
                errors.Add($"Title ({language}) cannot contain line breaks.");
            }

            if (SeasonValidator.ContainsNewline(translation.Description))
            {
                errors.Add($"Single description ({language}) cannot contain line breaks.");
            }

            if (SeasonValidator.ContainsNewline(translation.DescriptionMultiple))
            {
                errors.Add($"Multiple description ({language}) cannot contain line breaks.");
            }

            if (!string.IsNullOrWhiteSpace(translation.DescriptionMultiple)
                && SeasonValidator.ValidatePrintfSingleInt(translation.DescriptionMultiple) is { } formatError)
            {
                errors.Add($"Multiple description ({language}) {formatError}");
            }
        }

        SeasonValidator.ValidateRewards(command.Rewards, "Journal challenge rewards", requireAtLeastOne: true, message => errors.Add(message));

        return new ValidationResult(errors);
    }
}
