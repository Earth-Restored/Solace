using Solace.WebPortal.Common.Features.Challenges;
using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Tests;

public sealed class ChallengeValidatorsTests
{
    private static SeasonRewardsDto ValidRewards(int rubies = 10, int xp = 0)
        => new(rubies, xp, null, [], [], []);

    private static Dictionary<string, JournalChallengeTranslationDto> ValidTranslations(string? descMultiple = null)
        => new(StringComparer.Ordinal)
        {
            ["en_US"] = new("Title", "Do it once", descMultiple),
        };

    [Test]
    public async Task DailyChallengeValidator_ValidAndInvalidCommands()
    {
        var valid = new SaveDailyChallengeCommand(
            "building", 3, ChallengeObjectiveTypeDto.TappableCollected, null, null, 10, true,
            ValidTranslations("Collect %d tappables"), ValidRewards());
        await Assert.That(DailyChallengeValidator.Validate(valid).IsValid).IsTrue();

        var invalid = new SaveDailyChallengeCommand(
            "invalid-cat", 0, ChallengeObjectiveTypeDto.SeasonCapstone, null, null, 0, true,
            new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
            {
                ["en_US"] = new("Bad\nTitle", "", "No placeholder"),
            },
            ValidRewards(rubies: 0, xp: 0));
        var result = DailyChallengeValidator.Validate(invalid);
        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Count).IsGreaterThanOrEqualTo(5);
    }

    [Test]
    public async Task TappableChallengeValidator_ValidAndInvalidRarity()
    {
        var valid = new SaveTappableChallengeCommand(
            "collection", ChallengeRarityDto.Common, 1, ChallengeObjectiveTypeDto.TappableCollected, null, null, 5, true,
            ValidTranslations(), ValidRewards());
        await Assert.That(TappableChallengeValidator.Validate(valid).IsValid).IsTrue();

        var badRarity = valid with { Rarity = (ChallengeRarityDto)999 };
        var result = TappableChallengeValidator.Validate(badRarity);
        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Any(e => e.Contains("rarity", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task JournalChallengeValidator_ValidatesCategoryOrderThresholdAndMaxItems()
    {
        var valid = new SaveJournalChallengeCommand("blocks", 0, 5, true, ValidTranslations("Collect %d blocks"), ValidRewards());
        await Assert.That(JournalChallengeValidator.Validate(valid, maxItemsInCategory: 10).IsValid).IsTrue();

        var exceeds = JournalChallengeValidator.Validate(valid, maxItemsInCategory: 3);
        await Assert.That(exceeds.IsValid).IsFalse();
        await Assert.That(exceeds.Errors.Any(e => e.Contains("exceeds", StringComparison.OrdinalIgnoreCase))).IsTrue();

        var bad = new SaveJournalChallengeCommand("", -1, 2, true, new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal), ValidRewards(0, 0));
        var badResult = JournalChallengeValidator.Validate(bad);
        await Assert.That(badResult.IsValid).IsFalse();
        await Assert.That(badResult.Errors.Count).IsGreaterThanOrEqualTo(4);
    }

    [Test]
    public async Task DailyLoginConfigValidator_EnforcesSevenDaysAndDay7NonCrystalRule()
    {
        var days = Enumerable.Range(1, 7).Select(d => new DailyLoginRewardDayDto(
            Guid.NewGuid(),
            d,
            IncludeDailyCrystal: true,
            Rewards: d == 7 ? ValidRewards(rubies: 20, xp: 100) : ValidRewards(rubies: 5),
            Translations: new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal)
            {
                ["en_US"] = new($"Day {d}", null, null),
            })).ToList();

        var valid = new SaveDailyLoginConfigCommand(
            new Dictionary<string, JournalChallengeTranslationDto>(StringComparer.Ordinal) { ["en_US"] = new("Daily Login", null, null) },
            days);
        await Assert.That(DailyLoginConfigValidator.Validate(valid).IsValid).IsTrue();

        // Day 7 with only 1 non-crystal reward + 1 crystal reward should fail
        var crystalOnly = new SeasonRewardsDto(
            Rubies: 10,
            ExperiencePoints: 0,
            Level: null,
            Items: [new SeasonRewardItemDto(DailyLoginConfigValidator.CommonAdventureCrystalId, 1)],
            Buildplates: [],
            PersonaItems: []);
        days[6] = days[6] with { Rewards = crystalOnly };

        var invalidDay7 = DailyLoginConfigValidator.Validate(valid with { Days = days });
        await Assert.That(invalidDay7.IsValid).IsFalse();
        await Assert.That(invalidDay7.Errors.Any(e => e.Contains("Day 7", StringComparison.Ordinal))).IsTrue();

        // Wrong day count
        var wrongCount = DailyLoginConfigValidator.Validate(valid with { Days = [.. days.Take(6)] });
        await Assert.That(wrongCount.IsValid).IsFalse();
    }
}
