using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;
using Solace.EventBus.Client;
using Solace.StaticData;
using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;
using Solace.WebPortal.Features.Challenges.Journal;
using Solace.WebPortal.Features.Seasons;

namespace Solace.WebPortal.Features.Challenges;

internal static class ChallengeUtils
{
    public static RarityEF MapRarityToDb(ChallengeRarityDto rarity)
        => rarity switch
        {
            ChallengeRarityDto.Common => RarityEF.Common,
            ChallengeRarityDto.Uncommon => RarityEF.Uncommon,
            ChallengeRarityDto.Rare => RarityEF.Rare,
            ChallengeRarityDto.Epic => RarityEF.Epic,
            ChallengeRarityDto.Legendary => RarityEF.Legendary,
            _ => RarityEF.Common,
        };

    public static ChallengeRarityDto MapRarityToDto(RarityEF? rarity)
        => rarity switch
        {
            RarityEF.Common => ChallengeRarityDto.Common,
            RarityEF.Uncommon => ChallengeRarityDto.Uncommon,
            RarityEF.Rare => ChallengeRarityDto.Rare,
            RarityEF.Epic => ChallengeRarityDto.Epic,
            RarityEF.Legendary => ChallengeRarityDto.Legendary,
            _ => ChallengeRarityDto.Common,
        };

    public static void ValidateCatalogReferences(Guid? objectiveTarget, SeasonRewardsDto? rewards, StaticDataProvider staticData, string label, List<string> errors)
    {
        var itemsCatalog = staticData.Catalog.ItemsCatalog;

        if (objectiveTarget is { } targetId && targetId != Guid.Empty && !itemsCatalog.TryGetItem(targetId, out _))
        {
            errors.Add($"{label} references an unknown objective target item ({targetId}).");
        }

        if (rewards is not null)
        {
            foreach (var item in rewards.Items)
            {
                if (item.Id != Guid.Empty && !itemsCatalog.TryGetItem(item.Id, out _))
                {
                    errors.Add($"{label} rewards references an unknown reward item ({item.Id}).");
                }
            }
        }
    }

    public static async Task<Dictionary<string, Dictionary<string, string>>> LoadTranslationsByKeyAsync(EarthDbContext earthDb, IEnumerable<Guid> challengeIds, CancellationToken cancellationToken = default)
    {
        var translationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var challengeId in challengeIds)
        {
            JournalChallengeUtils.AddTranslationKeys(translationKeys, challengeId);
        }

        if (translationKeys.Count is 0)
        {
            return [with(StringComparer.Ordinal)];
        }

        var translations = await earthDb.ResourcePackTranslations
            .AsNoTracking()
            .Where(translation => translationKeys.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        return translations
            .GroupBy(translation => translation.Key, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.ToDictionary(translation => translation.Language, translation => translation.Value, StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    public static Dictionary<string, JournalChallengeTranslationDto> ExtractTranslations(
        Guid challengeId,
        Dictionary<string, Dictionary<string, string>> translationsByKey)
    {
        var titleKey = $"challenge_{challengeId}.title";
        var singleKey = $"challenge_{challengeId}.desc.single";
        var multiKey = $"challenge_{challengeId}.desc.multiple";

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

        var result = new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal);
        foreach (var language in languages)
        {
            string? title = null;
            string? single = null;
            string? multi = null;
            titleByLanguage?.TryGetValue(language, out title);
            singleByLanguage?.TryGetValue(language, out single);
            multiByLanguage?.TryGetValue(language, out multi);
            result[language] = new JournalChallengeTranslationDto(title, single, multi);
        }

        return result;
    }

    public static async Task<List<DailyChallengeDto>> ToDailyDtosAsync(EarthDbContext earthDb, IReadOnlyList<ChallengeDefinitionEF> challenges, CancellationToken cancellationToken = default)
    {
        if (challenges.Count is 0)
        {
            return [];
        }

        var translationsByKey = await LoadTranslationsByKeyAsync(earthDb, challenges.Select(challenge => challenge.Id), cancellationToken);
        return [.. challenges.Select(challenge => new DailyChallengeDto(
            challenge.Id,
            challenge.CategoryKey ?? "collection",
            challenge.TotalThreshold,
            SeasonUtils.MapObjectiveTypeToDto(challenge.ObjectiveType),
            challenge.ObjectiveTarget,
            challenge.ObjectiveMetadata,
            challenge.Weight,
            challenge.IsEnabled,
            ExtractTranslations(challenge.Id, translationsByKey),
            SeasonUtils.MapRewards(challenge.Rewards)
        ))];
    }

    public static async Task<List<TappableChallengeDto>> ToTappableDtosAsync(EarthDbContext earthDb, IReadOnlyList<ChallengeDefinitionEF> challenges, CancellationToken cancellationToken = default)
    {
        if (challenges.Count is 0)
        {
            return [];
        }

        var translationsByKey = await LoadTranslationsByKeyAsync(earthDb, challenges.Select(challenge => challenge.Id), cancellationToken);
        return [.. challenges.Select(challenge => new TappableChallengeDto(
            challenge.Id,
            challenge.CategoryKey ?? "collection",
            MapRarityToDto(challenge.Rarity),
            challenge.TotalThreshold,
            SeasonUtils.MapObjectiveTypeToDto(challenge.ObjectiveType),
            challenge.ObjectiveTarget,
            challenge.ObjectiveMetadata,
            challenge.Weight,
            challenge.IsEnabled,
            ExtractTranslations(challenge.Id, translationsByKey),
            SeasonUtils.MapRewards(challenge.Rewards)
        ))];
    }

    public static async Task DeleteChallengeDefinitionAndTokensAsync(EarthDbContext earthDb, ChallengeDefinitionEF challenge, CancellationToken cancellationToken = default)
    {
        var keysToRemove = new HashSet<string>(StringComparer.Ordinal);
        JournalChallengeUtils.AddTranslationKeys(keysToRemove, challenge.Id);

        var translations = await earthDb.ResourcePackTranslations
            .AsTracking()
            .Where(translation => keysToRemove.Contains(translation.Key))
            .ToListAsync(cancellationToken);

        if (translations.Count > 0)
        {
            earthDb.ResourcePackTranslations.RemoveRange(translations);
        }

        var assignmentInstanceIds = await earthDb.PlayerChallengeAssignments
            .AsNoTracking()
            .Where(assignment => assignment.ChallengeId == challenge.Id)
            .Select(assignment => assignment.InstanceId)
            .ToListAsync(cancellationToken);

        var tokenChallengeIds = assignmentInstanceIds.Append(challenge.Id).ToList();

        await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .Where(token => tokenChallengeIds.Contains(token.ChallengeId))
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .Where(token => tokenChallengeIds.Contains(token.ChallengeId))
            .ExecuteDeleteAsync(cancellationToken);

        earthDb.Challenges.Remove(challenge);
    }

    public static async Task<DailyLoginConfigDto> BuildDailyLoginConfigDtoAsync(
        EarthDbContext earthDb,
        ChallengeDefinitionEF root,
        IReadOnlyList<ChallengeDefinitionEF> days,
        CancellationToken cancellationToken = default)
    {
        var allIds = days.Select(day => day.Id).Append(root.Id);
        var translationsByKey = await LoadTranslationsByKeyAsync(earthDb, allIds, cancellationToken);
        var crystalId = DailyLoginConfigValidator.CommonAdventureCrystalId;

        var dayDtos = new List<DailyLoginRewardDayDto>(days.Count);
        foreach (var day in days.OrderBy(day => day.Order))
        {
            var mappedRewards = SeasonUtils.MapRewards(day.Rewards);
            var hasCrystal = mappedRewards.Items.Any(item => item.Id == crystalId && item.Amount > 0);
            var displayRewards = mappedRewards with { Items = [.. mappedRewards.Items.Where(item => item.Id != crystalId)], };

            dayDtos.Add(new DailyLoginRewardDayDto(
                day.Id,
                day.Order,
                hasCrystal,
                displayRewards,
                ExtractTranslations(day.Id, translationsByKey)
            ));
        }

        return new DailyLoginConfigDto(
            root.Id,
            ExtractTranslations(root.Id, translationsByKey),
            dayDtos
        );
    }

    public static async Task PublishChallengeUpdateAsync(EventBusClient eventBus, CancellationToken cancellationToken = default)
    {
        await eventBus.PublishAsync("challenges", "challenges_data_updated", string.Empty, cancellationToken);
        await eventBus.PublishAsync("resourcepack", "synthesize", string.Empty, cancellationToken);
    }
}
