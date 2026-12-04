using System.Text.RegularExpressions;

namespace Solace.WebPortal.Common.Features.Seasons;

public static partial class SeasonValidator
{
    public const int MaxChallengeOrder = 98;
    public const int MaxTextureFileSizeBytes = 2 * 1024 * 1024; // 2 MB
    public const int MinChallengeCount = 2;

    private static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public sealed record ValidationResult(
        IReadOnlyList<string> Errors,
        IReadOnlyDictionary<Guid, IReadOnlyList<string>> ChallengeErrors
    )
    {
        public bool IsValid => Errors.Count is 0;
    }

    public static ValidationResult Validate(SaveSeasonCommand command)
    {
        List<string> errors = [];
        var challengeErrors = new Dictionary<Guid, List<string>>();

        void AddChallengeError(Guid challengeId, string message)
        {
            errors.Add(message);
            if (challengeId != Guid.Empty)
            {
                if (!challengeErrors.TryGetValue(challengeId, out var list))
                {
                    list = [];
                    challengeErrors[challengeId] = list;
                }

                list.Add(message);
            }
        }

        if (command.SeasonNumber < 1)
        {
            errors.Add("Season number must be at least 1.");
        }

        ValidateSeasonTranslations(command.Translations, errors);

        if (command.ExclusiveRewards is not null)
        {
            ValidateRewards(command.ExclusiveRewards, "Season exclusive rewards", requireAtLeastOne: false, message => errors.Add(message));
        }

        if (command.Challenges.Count < MinChallengeCount)
        {
            errors.Add($"A season must have at least {MinChallengeCount} challenges (the game requires 2 exclusive reward slots).");
        }

        var challengeIds = new HashSet<Guid>();
        var usedOrders = new HashSet<int>();
        var challengesById = new Dictionary<Guid, SeasonChallengeDto>(command.Challenges.Count);
        var finalChallenges = new List<SeasonChallengeDto>();
        var playableRootCount = 0;

        foreach (var challenge in command.Challenges)
        {
            var label = $"Challenge #{challenge.Order}";

            if (challenge.Id == Guid.Empty)
            {
                errors.Add($"{label} must have a valid ID.");
            }
            else if (!challengeIds.Add(challenge.Id))
            {
                AddChallengeError(challenge.Id, $"Duplicate challenge ID detected: {challenge.Id}.");
            }
            else
            {
                challengesById[challenge.Id] = challenge;
            }

            if (challenge.Order < 1)
            {
                AddChallengeError(challenge.Id, "Challenge position (order) must be at least 1 (slot 0 is reserved).");
            }
            else if (challenge.Order > MaxChallengeOrder)
            {
                AddChallengeError(challenge.Id, $"{label} position exceeds the maximum allowed slot (#{MaxChallengeOrder}).");
            }
            else if (!usedOrders.Add(challenge.Order))
            {
                AddChallengeError(challenge.Id, $"Multiple challenges cannot occupy the same grid slot (#{challenge.Order}).");
            }

            if (challenge.TotalThreshold < 1)
            {
                AddChallengeError(challenge.Id, $"{label} threshold must be at least 1.");
            }

            if (!Enum.IsDefined(challenge.ObjectiveType))
            {
                AddChallengeError(challenge.Id, $"{label} has an invalid objective type.");
            }

            var isCapstone = challenge.ObjectiveType is ChallengeObjectiveTypeDto.SeasonCapstone;
            var isFinal = challenge.IsFinalSeasonChallenge || isCapstone;

            if (isFinal)
            {
                finalChallenges.Add(challenge);
            }

            if (isCapstone && challenge.PrerequisiteIds.Count is 0)
            {
                AddChallengeError(challenge.Id, $"{label} is a Season Capstone and must have at least one prerequisite.");
            }

            if (!isCapstone && challenge.PrerequisiteIds.Count is 0)
            {
                playableRootCount++;
            }

            ValidateChallengeTranslations(challenge, label, message => AddChallengeError(challenge.Id, message));
            ValidateRewards(challenge.Rewards, label, requireAtLeastOne: true, message => AddChallengeError(challenge.Id, message));
        }

        if (command.Challenges.Count > 0 && playableRootCount is 0)
        {
            errors.Add("At least one playable (non-capstone) challenge must have no prerequisites so players can start the season.");
        }

        if (finalChallenges.Count > 1)
        {
            var slots = string.Join(", ", finalChallenges.Select(challenge => $"#{challenge.Order}"));
            foreach (var finalChallenge in finalChallenges)
            {
                AddChallengeError(finalChallenge.Id, $"A season can only have one Final / Capstone challenge (found: {slots}).");
            }
        }

        var prereqsById = new Dictionary<Guid, IReadOnlyList<Guid>>(command.Challenges.Count);
        foreach (var challenge in command.Challenges)
        {
            var label = $"Challenge #{challenge.Order}";
            foreach (var prereqId in challenge.PrerequisiteIds)
            {
                if (prereqId == challenge.Id)
                {
                    AddChallengeError(challenge.Id, $"{label} cannot depend on itself.");
                    continue;
                }

                if (!challengesById.TryGetValue(prereqId, out var prereq))
                {
                    AddChallengeError(challenge.Id, $"{label} references a prerequisite that does not exist in this season.");
                    continue;
                }

                if (prereq.IsFinalSeasonChallenge || prereq.ObjectiveType is ChallengeObjectiveTypeDto.SeasonCapstone)
                {
                    AddChallengeError(challenge.Id, $"{label} cannot depend on Final / Capstone challenge #{prereq.Order}.");
                }
            }

            prereqsById[challenge.Id] = challenge.PrerequisiteIds;
        }

        if (HasCycle(prereqsById))
        {
            errors.Add("Challenge prerequisites contain a circular dependency.");
        }

        if (command.TextureOverrides is not null)
        {
            foreach (var (fileName, data) in command.TextureOverrides)
            {
                if (!TextureFileNameRegex().IsMatch(fileName))
                {
                    errors.Add($"Invalid texture filename '{fileName}'. Only .png filenames with letters, digits, underscores, and hyphens are allowed.");
                    continue;
                }

                if (data is null or [])
                {
                    errors.Add($"Texture '{fileName}' is empty.");
                    continue;
                }

                if (data.Length > MaxTextureFileSizeBytes)
                {
                    errors.Add($"Texture '{fileName}' exceeds the maximum allowed size of 2 MB.");
                    continue;
                }

                if (!IsValidPng(data))
                {
                    errors.Add($"Texture '{fileName}' is not a valid PNG image.");
                }
            }
        }

        return new ValidationResult(
            errors,
            challengeErrors.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value)
        );
    }

    public static bool IsValidPng(ReadOnlySpan<byte> data)
        => data.Length >= PngSignature.Length && data[..PngSignature.Length].SequenceEqual(PngSignature);

    private static void ValidateSeasonTranslations(IReadOnlyDictionary<string, SeasonTranslationDto> translations, List<string> errors)
    {
        if (!translations.TryGetValue("en_US", out var defaultTranslation))
        {
            errors.Add("Season en_US translation is required (Name and Description).");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(defaultTranslation.Name))
            {
                errors.Add("Season Name (en_US) is required.");
            }

            if (string.IsNullOrWhiteSpace(defaultTranslation.Description))
            {
                errors.Add("Season Description (en_US) is required.");
            }
        }

        foreach (var (language, translation) in translations)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                errors.Add("Translation language code cannot be empty.");
                continue;
            }

            CheckNoNewlines(translation.Name, $"Season Name ({language})", errors);
            CheckNoNewlines(translation.Description, $"Season Description ({language})", errors);
            CheckNoNewlines(translation.IntroBody, $"Season Intro Body ({language})", errors);
            CheckNoNewlines(translation.EventProgress, $"Season Progress Text ({language})", errors);
            CheckNoNewlines(translation.EventComplete, $"Season Complete Text ({language})", errors);
        }
    }

    private static void ValidateChallengeTranslations(SeasonChallengeDto challenge, string label, Action<string> addError)
    {
        if (!challenge.Translations.TryGetValue("en_US", out var defaultTranslation))
        {
            addError($"{label} is missing an en_US description.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(defaultTranslation.Description))
            {
                addError($"{label} requires an en_US single description.");
            }

            if (challenge.TotalThreshold > 1 && string.IsNullOrWhiteSpace(defaultTranslation.DescriptionMultiple))
            {
                addError($"{label} has threshold {challenge.TotalThreshold} (> 1) and requires an en_US multiple description (using %d).");
            }
        }

        foreach (var (language, translation) in challenge.Translations)
        {
            if (string.IsNullOrWhiteSpace(language))
            {
                addError($"{label} has a translation with an empty language code.");
                continue;
            }

            if (ContainsNewline(translation.Description))
            {
                addError($"{label} single description ({language}) cannot contain line breaks.");
            }

            if (ContainsNewline(translation.DescriptionMultiple))
            {
                addError($"{label} multiple description ({language}) cannot contain line breaks.");
            }

            if (!string.IsNullOrWhiteSpace(translation.DescriptionMultiple)
                && ValidatePrintfSingleInt(translation.DescriptionMultiple) is { } formatError)
            {
                addError($"{label} multiple description ({language}) {formatError}");
            }
        }
    }

    internal static void ValidateRewards(SeasonRewardsDto? rewards, string ownerLabel, bool requireAtLeastOne, Action<string> addError)
    {
        if (rewards is null)
        {
            if (requireAtLeastOne)
            {
                addError($"{ownerLabel} must have at least one reward.");
            }

            return;
        }

        if (rewards.Rubies < 0)
        {
            addError($"{ownerLabel} cannot have negative rubies.");
        }

        if (rewards.ExperiencePoints < 0)
        {
            addError($"{ownerLabel} cannot have negative experience points.");
        }

        if (rewards.Level is <= 0)
        {
            addError($"{ownerLabel} level reward must be at least 1 when set.");
        }

        foreach (var item in rewards.Items)
        {
            if (item.Id == Guid.Empty)
            {
                addError($"{ownerLabel} contains a reward item with an empty ID.");
            }

            if (item.Amount < 1)
            {
                addError($"{ownerLabel} contains a reward item with an amount less than 1.");
            }
        }

        if (rewards.Buildplates.Any(id => id == Guid.Empty))
        {
            addError($"{ownerLabel} contains an empty buildplate reward ID.");
        }

        if (rewards.PersonaItems.Any(id => id == Guid.Empty))
        {
            addError($"{ownerLabel} contains an empty persona item reward ID.");
        }

        if (requireAtLeastOne)
        {
            var hasAnyReward = rewards.Rubies > 0
                || rewards.ExperiencePoints > 0
                || rewards.Level is > 0
                || rewards.Items.Count > 0
                || rewards.Buildplates.Count > 0
                || rewards.PersonaItems.Count > 0;

            if (!hasAnyReward)
            {
                addError($"{ownerLabel} must grant at least one reward (rubies, XP, item, buildplate, or persona item).");
            }
        }
    }

    internal static string? ValidatePrintfSingleInt(string text)
    {
        var intSpecifierCount = 0;

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '%')
            {
                continue;
            }

            if (i + 1 >= text.Length)
            {
                return "has a trailing '%' (use '%%' for a literal percent sign).";
            }

            var next = text[i + 1];
            if (next == '%')
            {
                i++;
                continue;
            }

            if (next is 'd' or 'i' or 'u')
            {
                intSpecifierCount++;
                i++;
                continue;
            }

            return $"contains unsupported format specifier '%{next}' which can crash the game client (only '%d' and '%%' are allowed).";
        }

        if (intSpecifierCount > 1)
        {
            return "contains multiple '%d' placeholders (the game client only passes one number and may crash).";
        }

        return null;
    }

    internal static bool ContainsNewline(string? value)
        => !string.IsNullOrEmpty(value) && (value.Contains('\n') || value.Contains('\r'));

    private static void CheckNoNewlines(string? value, string fieldName, List<string> errors)
    {
        if (ContainsNewline(value))
        {
            errors.Add($"{fieldName} cannot contain line breaks.");
        }
    }

    private static bool HasCycle(Dictionary<Guid, IReadOnlyList<Guid>> prereqsById)
    {
        // 0 = unvisited, 1 = visiting, 2 = visited
        var state = new Dictionary<Guid, int>(prereqsById.Count);

        bool Dfs(Guid id)
        {
            if (state.TryGetValue(id, out var currentState))
            {
                return currentState == 1;
            }

            state[id] = 1;

            if (prereqsById.TryGetValue(id, out var prereqs))
            {
                foreach (var prereq in prereqs)
                {
                    if (Dfs(prereq))
                    {
                        return true;
                    }
                }
            }

            state[id] = 2;

            return false;
        }

        foreach (var id in prereqsById.Keys)
        {
            if (Dfs(id))
            {
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex(@"^[a-zA-Z0-9_\-]+\.png$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex TextureFileNameRegex();
}
