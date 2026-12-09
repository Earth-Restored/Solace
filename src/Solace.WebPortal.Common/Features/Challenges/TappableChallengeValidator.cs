namespace Solace.WebPortal.Common.Features.Challenges;

public static class TappableChallengeValidator
{
    public sealed record ValidationResult(IReadOnlyList<string> Errors)
    {
        public bool IsValid => Errors.Count is 0;
    }

    public static ValidationResult Validate(SaveTappableChallengeCommand command)
    {
        List<string> errors = [];

        if (!Enum.IsDefined(command.Rarity))
        {
            errors.Add("A valid challenge rarity is required.");
        }

        DailyChallengeValidator.ValidateCommonFields(
            command.Category,
            command.TotalThreshold,
            command.ObjectiveType,
            command.Weight,
            command.Translations,
            command.Rewards,
            "Tappable challenge rewards",
            errors);

        return new ValidationResult(errors);
    }
}
