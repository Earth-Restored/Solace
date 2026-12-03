using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.ResourcePacks;
using Solace.StaticData;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges.Journal;

internal static class JournalChallengeUtils
{
    public static (string? Error, string? CanonicalCategory) ValidateSaveCommand(SaveJournalChallengeCommand command, StaticDataProvider staticData)
    {
        var itemsCatalog = staticData.Catalog.ItemsCatalog;
        var trimmedCategory = command.Category?.Trim() ?? string.Empty;

        string? canonicalCategory = null;
        int? itemCount = null;
        if (!string.IsNullOrWhiteSpace(trimmedCategory))
        {
            foreach (var (groupName, ids) in itemsCatalog.JournalGroups)
            {
                if (string.Equals(groupName, trimmedCategory, StringComparison.OrdinalIgnoreCase))
                {
                    canonicalCategory = staticData.Catalog.ItemJournalGroupsCatalog.TryGetGroup(groupName, out var journalGroup)
                        ? journalGroup.Name
                        : groupName;
                    itemCount = ids.Count;
                    break;
                }
            }
        }

        var result = JournalChallengeValidator.Validate(command, itemCount);
        List<string> errors = [.. result.Errors];

        if (!string.IsNullOrWhiteSpace(trimmedCategory) && canonicalCategory is null)
        {
            errors.Add($"Unknown journal category '{trimmedCategory}'. It must match a journalEntry.group in items.json.");
        }

        if (command.Rewards is not null)
        {
            foreach (var item in command.Rewards.Items)
            {
                if (item.Id != Guid.Empty && !itemsCatalog.TryGetItem(item.Id, out _))
                {
                    errors.Add($"Journal challenge rewards references an unknown reward item ({item.Id}).");
                }
            }
        }

        return (errors.Count > 0 ? string.Join("\n", errors) : null, canonicalCategory);
    }

    public static async Task<List<JournalChallengeDto>> ToDtosAsync(EarthDbContext earthDb, IReadOnlyList<ChallengeDefinitionEF> challenges, CancellationToken cancellationToken)
    {
        if (challenges.Count is 0)
        {
            return [];
        }

        var translationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var challenge in challenges)
        {
            AddTranslationKeys(translationKeys, challenge.Id);
        }

        var translations = await earthDb.ResourcePackTranslations
            .AsNoTracking()
            .Where(translation => translationKeys.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        var translationsByKey = translations
            .GroupBy(translation => translation.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(translation => translation.Language, translation => translation.Value, StringComparer.Ordinal),
                StringComparer.Ordinal);

        var result = new List<JournalChallengeDto>(challenges.Count);
        foreach (var challenge in challenges)
        {
            result.Add(ToDto(challenge, translationsByKey));
        }

        return result;
    }

    public static async Task<JournalChallengeDto> ToDtoAsync(EarthDbContext earthDb, ChallengeDefinitionEF challenge, CancellationToken cancellationToken)
    {
        var list = await ToDtosAsync(earthDb, [challenge], cancellationToken);
        return list[0];
    }

    public static async Task ReplaceTranslationsAsync(EarthDbContext earthDb, Guid challengeId, IReadOnlyDictionary<string, JournalChallengeTranslationDto> translations, CancellationToken cancellationToken)
    {
        var keysToRemove = new HashSet<string>(StringComparer.Ordinal);
        AddTranslationKeys(keysToRemove, challengeId);

        var existing = await earthDb.ResourcePackTranslations
            .AsTracking()
            .Where(translation => keysToRemove.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        if (existing.Count > 0)
        {
            earthDb.ResourcePackTranslations.RemoveRange(existing);
        }

        var newEntries = new Dictionary<(string Language, string Key), string>();

        void SetEntry(string language, string key, string? value)
        {
            var trimmedLang = language.Trim();
            if (string.IsNullOrWhiteSpace(trimmedLang) || string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            newEntries[(trimmedLang, key)] = value.Trim();
        }

        foreach (var (language, translation) in translations)
        {
            SetEntry(language, $"challenge_{challengeId}.title", translation.Title);
            SetEntry(language, $"challenge_{challengeId}.desc.single", translation.Description);
            SetEntry(language, $"challenge_{challengeId}.desc.multiple", translation.DescriptionMultiple);
        }

        foreach (var ((language, key), value) in newEntries)
        {
            earthDb.ResourcePackTranslations.Add(new ResourcePackTranslationEF
            {
                Language = language,
                Key = key,
                Value = value,
            });
        }
    }

    public static void AddTranslationKeys(HashSet<string> keys, Guid challengeId)
    {
        keys.Add($"challenge_{challengeId}.title");
        keys.Add($"challenge_{challengeId}.desc.single");
        keys.Add($"challenge_{challengeId}.desc.multiple");
    }

    private static JournalChallengeDto ToDto(ChallengeDefinitionEF challenge, Dictionary<string, Dictionary<string, string>> translationsByKey)
    {
        var titleKey = $"challenge_{challenge.Id}.title";
        var singleKey = $"challenge_{challenge.Id}.desc.single";
        var multiKey = $"challenge_{challenge.Id}.desc.multiple";

        translationsByKey.TryGetValue(titleKey, out var titleByLanguage);
        translationsByKey.TryGetValue(singleKey, out var singleByLanguage);
        translationsByKey.TryGetValue(multiKey, out var multiByLanguage);

        var languages = new HashSet<string>(StringComparer.Ordinal);
        if (titleByLanguage is not null)
        {
            languages.UnionWith(titleByLanguage.Keys);
        }

        if (singleByLanguage is not null)
        {
            languages.UnionWith(singleByLanguage.Keys);
        }

        if (multiByLanguage is not null)
        {
            languages.UnionWith(multiByLanguage.Keys);
        }

        var challengeTranslations = new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal);
        foreach (var language in languages)
        {
            string? title = null;
            string? single = null;
            string? multi = null;
            titleByLanguage?.TryGetValue(language, out title);
            singleByLanguage?.TryGetValue(language, out single);
            multiByLanguage?.TryGetValue(language, out multi);
            challengeTranslations[language] = new JournalChallengeTranslationDto(title, single, multi);
        }

        return new JournalChallengeDto(
            challenge.Id,
            challenge.CategoryKey ?? string.Empty,
            challenge.Order,
            challenge.TotalThreshold,
            challenge.IsEnabled,
            challengeTranslations,
            SeasonUtils.MapRewards(challenge.Rewards)
        );
    }
}
