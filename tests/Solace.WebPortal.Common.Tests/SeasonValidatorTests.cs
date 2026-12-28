using Solace.WebPortal.Common.Features.Seasons;

namespace Solace.WebPortal.Common.Tests;

public sealed class SeasonValidatorTests
{
    private static SeasonRewardsDto ValidRewards()
        => new(10, 50, null, [], [], []);

    private static SeasonChallengeDto CreateChallenge(Guid id, int order, IReadOnlyList<Guid>? prereqs = null, bool isCapstone = false, bool isFinal = false)
        => new(
            Id: id,
            Order: order,
            TotalThreshold: 1,
            PrerequisiteIds: prereqs ?? [],
            PrerequisiteIsOr: false,
            IsFinalSeasonChallenge: isFinal,
            IsSeasonCapstone: isCapstone,
            Translations: new Dictionary<string, ChallengeTranslationDto>(StringComparer.Ordinal)
            {
                ["en_US"] = new("Complete challenge", null),
            },
            Rewards: ValidRewards(),
            ObjectiveType: isCapstone ? ChallengeObjectiveTypeDto.SeasonCapstone : ChallengeObjectiveTypeDto.TappableCollected);

    private static SaveSeasonCommand CreateValidSeason()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        return new SaveSeasonCommand(
            SeasonNumber: 1,
            Translations: new Dictionary<string, SeasonTranslationDto>(StringComparer.Ordinal)
            {
                ["en_US"] = new("Season 1", "Desc", "Intro", "Progress", "Complete"),
            },
            ExclusiveRewards: ValidRewards(),
            Challenges:
            [
                CreateChallenge(id1, 1),
                CreateChallenge(id2, 2, prereqs: [id1], isCapstone: true, isFinal: true),
            ]);
    }

    [Test]
    public async Task Validate_ValidSeason_ReturnsIsValidTrue()
    {
        var result = SeasonValidator.Validate(CreateValidSeason());
        await Assert.That(result.IsValid).IsTrue();
    }

    [Test]
    public async Task Validate_DuplicateOrder_SelfDependency_Cycle_And_InvalidTexture_Fails()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var cyclic = new SaveSeasonCommand(
            SeasonNumber: 0,
            Translations: new Dictionary<string, SeasonTranslationDto>(StringComparer.Ordinal),
            ExclusiveRewards: null,
            Challenges:
            [
                CreateChallenge(id1, 1, prereqs: [id2]),
                CreateChallenge(id2, 1, prereqs: [id1]),
            ],
            TextureOverrides: new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["banner.png"] = [1, 2, 3, 4], // invalid PNG signature
            });

        var result = SeasonValidator.Validate(cyclic);
        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Any(e => e.Contains("Season number", StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(result.Errors.Any(e => e.Contains("same grid slot", StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(result.Errors.Any(e => e.Contains("PNG", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Validate_MultipleCapstones_Or_CapstoneWithoutPrereq_Fails()
    {
        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();
        var id3 = Guid.NewGuid();

        var cmd = CreateValidSeason() with
        {
            Challenges =
            [
                CreateChallenge(id1, 1),
                CreateChallenge(id2, 2, prereqs: [], isCapstone: true, isFinal: true),
                CreateChallenge(id3, 3, prereqs: [id1], isCapstone: true, isFinal: true),
            ],
        };

        var result = SeasonValidator.Validate(cmd);
        await Assert.That(result.IsValid).IsFalse();
        await Assert.That(result.Errors.Any(e => e.Contains("only have one Final / Capstone", StringComparison.OrdinalIgnoreCase))).IsTrue();
        await Assert.That(result.Errors.Any(e => e.Contains("must have at least one prerequisite", StringComparison.OrdinalIgnoreCase))).IsTrue();
    }

    [Test]
    public async Task Validate_ValidPngTextureOverride_Succeeds()
    {
        byte[] validPngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00];
        var cmd = CreateValidSeason() with
        {
            TextureOverrides = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["icon.png"] = validPngHeader,
            },
        };

        var result = SeasonValidator.Validate(cmd);
        await Assert.That(result.IsValid).IsTrue();
    }
}
