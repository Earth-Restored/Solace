#pragma warning disable MA0048 // File name must match type name
using System.Collections.Frozen;
using System.Text.Json;

namespace Solace.StaticData;

public sealed class ChallengesCatalog
{
    public readonly Version Version;
    public readonly FrozenDictionary<Guid, SeasonDefinition> Seasons;
    public readonly FrozenDictionary<Guid, SeasonChallengeDefinition> SeasonChallenges;
    public readonly FrozenDictionary<Guid, JournalChallengeDefinition> JournalChallenges;
    public readonly FrozenDictionary<Guid, DailyChallengeDefinition> DailyChallenges;
    public readonly FrozenDictionary<Guid, TappableChallengeDefinition> TappableChallenges;
    public readonly FrozenDictionary<Guid, DailyLoginChallengeDefinition> DailyLoginChallenges;
    public readonly FrozenDictionary<Guid, OobeChallengeDefinition> OobeChallenges;

    internal ChallengesCatalog(string dir)
    {
        Version = Version.Parse(File.ReadAllText(Path.Combine(dir, "version.txt")).Trim());

        var seasonsList = new List<SeasonDefinition>();
        var seasonChallengesList = new List<SeasonChallengeDefinition>();
        var seasonsDir = Path.Combine(dir, "seasons");
        if (Directory.Exists(seasonsDir))
        {
            foreach (var subDir in Directory.EnumerateDirectories(seasonsDir))
            {
                var infoFile = Path.Combine(subDir, "info.json");
                if (!File.Exists(infoFile))
                {
                    continue;
                }

                using var stream = File.OpenRead(infoFile);
                var season = JsonSerializer.Deserialize(stream, AppJsonContext.Default.SeasonDefinition);

                if (season is not null)
                {
                    var texturesDir = Path.Combine(subDir, "textures");
                    var textureFiles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(texturesDir))
                    {
                        foreach (var filePath in Directory.EnumerateFiles(texturesDir, "*.*", SearchOption.AllDirectories))
                        {
                            var relPath = Path.GetRelativePath(texturesDir, filePath).Replace('\\', '/');
                            var rpKey = $"textures/ui/seasons/{season.Key}/{relPath}";
                            textureFiles[rpKey] = filePath;
                        }
                    }

                    var challenges = new List<SeasonChallengeDefinition>(season.Challenges.Count);
                    for (var i = 0; i < season.Challenges.Count; i++)
                    {
                        var challenge = season.Challenges[i];
                        var isFinal = challenge.IsFinalSeasonChallenge || i == season.Challenges.Count - 1 || challenge.ObjectiveType == ObjectiveType.SeasonCapstone;
                        challenge = challenge with
                        {
                            IsFinalSeasonChallenge = isFinal
                        };

                        challenges.Add(challenge);
                    }

                    var updatedSeason = season with
                    {
                        Challenges = challenges,
                        TextureFiles = textureFiles.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase)
                    };
                    seasonsList.Add(updatedSeason);
                    seasonChallengesList.AddRange(challenges);
                }
            }
        }

        var journalChallengesList = new List<JournalChallengeDefinition>();
        var journalDir = Path.Combine(dir, "journal");

        if (Directory.Exists(journalDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(journalDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                using var stream = File.OpenRead(filePath);
                var journalChallenge = JsonSerializer.Deserialize(stream, AppJsonContext.Default.JournalChallengeDefinition);
                if (journalChallenge is null)
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(filePath);
                if (Guid.TryParse(fileName, out var fileGuid) && fileGuid != journalChallenge.Id)
                {
                    throw new InvalidDataException($"Journal challenge file '{filePath}' id '{journalChallenge.Id}' does not match filename '{fileName}'.");
                }

                if (string.IsNullOrWhiteSpace(journalChallenge.Category))
                {
                    throw new InvalidDataException($"Journal challenge '{journalChallenge.Id}' has an empty category.");
                }

                if (journalChallenge.TotalThreshold < 1)
                {
                    throw new InvalidDataException($"Journal challenge '{journalChallenge.Id}' must have totalThreshold >= 1.");
                }

                journalChallengesList.Add(journalChallenge with
                {
                    Category = journalChallenge.Category.Trim(),
                });
            }
        }

        var dailyChallengesList = new List<DailyChallengeDefinition>();
        var dailyDir = Path.Combine(dir, "daily");
        if (Directory.Exists(dailyDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(dailyDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                using var stream = File.OpenRead(filePath);
                var dailyChallenge = JsonSerializer.Deserialize(stream, AppJsonContext.Default.DailyChallengeDefinition);
                if (dailyChallenge is null)
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(filePath);
                if (Guid.TryParse(fileName, out var fileGuid) && fileGuid != dailyChallenge.Id)
                {
                    throw new InvalidDataException($"Daily challenge file '{filePath}' id '{dailyChallenge.Id}' does not match filename '{fileName}'.");
                }

                if (string.IsNullOrWhiteSpace(dailyChallenge.Category))
                {
                    throw new InvalidDataException($"Daily challenge '{dailyChallenge.Id}' has an empty category.");
                }

                if (dailyChallenge.TotalThreshold < 1)
                {
                    throw new InvalidDataException($"Daily challenge '{dailyChallenge.Id}' must have totalThreshold >= 1.");
                }

                if (dailyChallenge.Weight < 1)
                {
                    throw new InvalidDataException($"Daily challenge '{dailyChallenge.Id}' must have weight >= 1.");
                }

                dailyChallengesList.Add(dailyChallenge with
                {
                    Category = dailyChallenge.Category.Trim().ToLowerInvariant(),
                    ObjectiveMetadata = string.IsNullOrWhiteSpace(dailyChallenge.ObjectiveMetadata) ? null : dailyChallenge.ObjectiveMetadata.Trim(),
                });
            }
        }

        var tappableChallengesList = new List<TappableChallengeDefinition>();
        var tappableDir = Path.Combine(dir, "tappable");
        if (Directory.Exists(tappableDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(tappableDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                using var stream = File.OpenRead(filePath);
                var tappableChallenge = JsonSerializer.Deserialize(stream, AppJsonContext.Default.TappableChallengeDefinition);
                if (tappableChallenge is null)
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(filePath);
                if (Guid.TryParse(fileName, out var fileGuid) && fileGuid != tappableChallenge.Id)
                {
                    throw new InvalidDataException($"Tappable challenge file '{filePath}' id '{tappableChallenge.Id}' does not match filename '{fileName}'.");
                }

                if (string.IsNullOrWhiteSpace(tappableChallenge.Category))
                {
                    throw new InvalidDataException($"Tappable challenge '{tappableChallenge.Id}' has an empty category.");
                }

                if (tappableChallenge.TotalThreshold < 1)
                {
                    throw new InvalidDataException($"Tappable challenge '{tappableChallenge.Id}' must have totalThreshold >= 1.");
                }

                if (tappableChallenge.Weight < 1)
                {
                    throw new InvalidDataException($"Tappable challenge '{tappableChallenge.Id}' must have weight >= 1.");
                }

                tappableChallengesList.Add(tappableChallenge with
                {
                    Category = tappableChallenge.Category.Trim().ToLowerInvariant(),
                    ObjectiveMetadata = string.IsNullOrWhiteSpace(tappableChallenge.ObjectiveMetadata) ? null : tappableChallenge.ObjectiveMetadata.Trim(),
                });
            }
        }

        var dailyLoginChallengesList = new List<DailyLoginChallengeDefinition>();
        var dailyLoginFile = Path.Combine(dir, "daily_login", "rewards.json");
        if (File.Exists(dailyLoginFile))
        {
            using var stream = File.OpenRead(dailyLoginFile);
            var definitions = JsonSerializer.Deserialize(stream, AppJsonContext.Default.DailyLoginChallengeDefinitionArray);
            if (definitions is not null)
            {
                foreach (var definition in definitions)
                {
                    if (definition.TotalThreshold < 1)
                    {
                        throw new InvalidDataException($"Daily login challenge '{definition.Id}' must have totalThreshold >= 1.");
                    }

                    dailyLoginChallengesList.Add(definition);
                }
            }
        }

        var oobeChallengesList = new List<OobeChallengeDefinition>();
        var oobeDir = Path.Combine(dir, "oobe");
        if (Directory.Exists(oobeDir))
        {
            foreach (var filePath in Directory.EnumerateFiles(oobeDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                using var stream = File.OpenRead(filePath);
                var oobeChallenge = JsonSerializer.Deserialize(stream, AppJsonContext.Default.OobeChallengeDefinition);
                if (oobeChallenge is null)
                {
                    continue;
                }

                var fileName = Path.GetFileNameWithoutExtension(filePath);
                if (Guid.TryParse(fileName, out var fileGuid) && fileGuid != oobeChallenge.Id)
                {
                    throw new InvalidDataException($"OOBE challenge file '{filePath}' id '{oobeChallenge.Id}' does not match filename '{fileName}'.");
                }

                if (oobeChallenge.TotalThreshold < 1)
                {
                    throw new InvalidDataException($"OOBE challenge '{oobeChallenge.Id}' must have totalThreshold >= 1.");
                }

                oobeChallengesList.Add(oobeChallenge);
            }
        }

        Seasons = seasonsList.ToFrozenDictionary(season => season.Id);
        SeasonChallenges = seasonChallengesList.ToFrozenDictionary(challenge => challenge.Id);
        JournalChallenges = journalChallengesList.ToFrozenDictionary(challenge => challenge.Id);
        DailyChallenges = dailyChallengesList.ToFrozenDictionary(challenge => challenge.Id);
        TappableChallenges = tappableChallengesList.ToFrozenDictionary(challenge => challenge.Id);
        DailyLoginChallenges = dailyLoginChallengesList.ToFrozenDictionary(challenge => challenge.Id);
        OobeChallenges = oobeChallengesList.ToFrozenDictionary(challenge => challenge.Id);
    }

    public sealed record SeasonDefinition(
        Guid Id,
        int SeasonNumber,
        IReadOnlyList<SeasonChallengeDefinition> Challenges,
        IReadOnlyDictionary<string, SeasonTranslation> Translations,
        Rewards? ExclusiveRewards = null
    )
    {
        public string Key => field ??= $"season_{SeasonNumber}";

        public IReadOnlyDictionary<string, string> TextureFiles { get; init; } = FrozenDictionary<string, string>.Empty;

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
        {
            foreach (var (lang, translation) in Translations)
            {
                if (translation.Name is not null)
                {
                    yield return (lang, $"seasons.{Key}.event_name", translation.Name);
                }

                if (translation.Description is not null)
                {
                    yield return (lang, $"seasons.{Key}.event_description", translation.Description);
                }

                if (translation.IntroBody is not null)
                {
                    yield return (lang, $"seasons.{Key}.intro.body", translation.IntroBody);
                }

                if (translation.EventProgress is not null)
                {
                    yield return (lang, $"seasons.{Key}.progress", translation.EventProgress);
                }

                if (translation.EventComplete is not null)
                {
                    yield return (lang, $"seasons.{Key}.complete", translation.EventComplete);
                }
            }

            foreach (var challenge in Challenges)
            {
                foreach (var (lang, translation) in challenge.Translations)
                {
                    if (translation.Title is not null)
                    {
                        yield return (lang, $"challenge_{challenge.Id}.title", translation.Title);
                    }

                    if (translation.Description is not null)
                    {
                        yield return (lang, $"challenge_{challenge.Id}.desc.single", translation.Description);
                    }

                    if (translation.DescriptionMultiple is not null)
                    {
                        yield return (lang, $"challenge_{challenge.Id}.desc.multiple", translation.DescriptionMultiple);
                    }
                }
            }
        }
    }

    public sealed record SeasonChallengeDefinition(
        Guid Id,
        int Order,
        int TotalThreshold,
        ObjectiveType ObjectiveType,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Guid? ParentId = null,
        IReadOnlyList<Guid>? PrerequisiteIds = null,
        LogicalCondition PrerequisiteLogicalCondition = LogicalCondition.And,
        Guid? ObjectiveTarget = null,
        bool IsFinalSeasonChallenge = false,
        Rewards? Rewards = null
    )
    {
        public IReadOnlyList<Guid> PrerequisiteIds { get; init; } = PrerequisiteIds ?? [];
        public Rewards Rewards { get; init; } = Rewards ?? new();
    }

    public sealed record JournalChallengeDefinition(
        Guid Id,
        string Category,
        int Order,
        int TotalThreshold,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Rewards? Rewards = null
    )
    {
        public Rewards Rewards { get; init; } = Rewards ?? new();

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
            => EnumerateChallengeTranslations(Id, Translations);
    }

    public sealed record DailyChallengeDefinition(
        Guid Id,
        string Category,
        int TotalThreshold,
        ObjectiveType ObjectiveType,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Guid? ObjectiveTarget = null,
        string? ObjectiveMetadata = null,
        int Weight = 1,
        Rewards? Rewards = null
    )
    {
        public Rewards Rewards { get; init; } = Rewards ?? new();

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
            => EnumerateChallengeTranslations(Id, Translations);
    }

    public sealed record TappableChallengeDefinition(
        Guid Id,
        string Category,
        ChallengeRarity Rarity,
        int TotalThreshold,
        ObjectiveType ObjectiveType,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Guid? ObjectiveTarget = null,
        string? ObjectiveMetadata = null,
        int Weight = 1,
        Rewards? Rewards = null
    )
    {
        public Rewards Rewards { get; init; } = Rewards ?? new();

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
            => EnumerateChallengeTranslations(Id, Translations);
    }

    public sealed record DailyLoginChallengeDefinition(
        Guid Id,
        int Order,
        int TotalThreshold,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Guid? ParentId = null,
        IReadOnlyList<Guid>? PrerequisiteIds = null,
        Rewards? Rewards = null
    )
    {
        public IReadOnlyList<Guid> PrerequisiteIds { get; init; } = PrerequisiteIds ?? [];
        public Rewards Rewards { get; init; } = Rewards ?? new();

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
            => EnumerateChallengeTranslations(Id, Translations);
    }

    public sealed record OobeChallengeDefinition(
        Guid Id,
        int Order,
        int TotalThreshold,
        ObjectiveType ObjectiveType,
        IReadOnlyDictionary<string, ChallengeTranslation> Translations,
        Guid? ObjectiveTarget = null,
        string? ObjectiveMetadata = null,
        Rewards? Rewards = null
    )
    {
        public Rewards Rewards { get; init; } = Rewards ?? new();

        public IEnumerable<(string Language, string Key, string Value)> GetAllTranslations()
            => EnumerateChallengeTranslations(Id, Translations);
    }

    private static IEnumerable<(string Language, string Key, string Value)> EnumerateChallengeTranslations(
        Guid id,
        IReadOnlyDictionary<string, ChallengeTranslation> translations)
    {
        foreach (var (lang, translation) in translations)
        {
            if (translation.Title is not null)
            {
                yield return (lang, $"challenge_{id}.title", translation.Title);
            }

            if (translation.Description is not null)
            {
                yield return (lang, $"challenge_{id}.desc.single", translation.Description);
            }

            if (translation.DescriptionMultiple is not null)
            {
                yield return (lang, $"challenge_{id}.desc.multiple", translation.DescriptionMultiple);
            }
        }
    }

    public sealed record SeasonTranslation(
        string? Name = null,
        string? Description = null,
        string? IntroBody = null,
        string? EventProgress = null,
        string? EventComplete = null
    );

    public sealed record ChallengeTranslation(
        string? Description = null,
        string? DescriptionMultiple = null,
        string? Title = null
    );

    public sealed record Rewards(
        int? Rubies = null,
        int? ExperiencePoints = null,
        int? Level = null,
        IReadOnlyList<Rewards.RewardItem>? Inventory = null,
        IReadOnlyList<Guid>? Buildplates = null,
        IReadOnlyList<Rewards.RewardChallenge>? Challenges = null,
        IReadOnlyList<Guid>? PersonaItems = null,
        IReadOnlyList<Rewards.RewardUtilityBlock>? UtilityBlocks = null
    )
    {
        public IReadOnlyList<RewardItem> Inventory { get; init; } = Inventory ?? [];
        public IReadOnlyList<Guid> Buildplates { get; init; } = Buildplates ?? [];
        public IReadOnlyList<RewardChallenge> Challenges { get; init; } = Challenges ?? [];
        public IReadOnlyList<Guid> PersonaItems { get; init; } = PersonaItems ?? [];
        public IReadOnlyList<RewardUtilityBlock> UtilityBlocks { get; init; } = UtilityBlocks ?? [];

        public sealed record RewardItem(
            Guid Id,
            int Amount
        );

        public sealed record RewardChallenge(
            Guid Id
        );

        public sealed record RewardUtilityBlock();
    }
}
