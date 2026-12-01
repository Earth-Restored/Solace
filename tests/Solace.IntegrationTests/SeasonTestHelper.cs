using Microsoft.EntityFrameworkCore;
using Solace.Db.Earth;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Player;

namespace Solace.IntegrationTests;

internal sealed class SeasonTestHelper : IAsyncDisposable
{
    public static readonly Guid RewardItemId = Guid.Parse("8765f3ca-41b4-455e-a8b6-81358e250ee1");
    public static readonly Guid CraftOutputRedstoneDustId = Guid.Parse("45a12ea7-aee9-e377-3d1e-f7fb27c8cbcc");
    public static readonly Guid SmeltOutputIronIngotId = Guid.Parse("8765f3ca-41b4-455e-a8b6-81358e250ee1");
    public static readonly Guid TestMilestonePersonaId = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly Guid TestCapstonePersonaId = Guid.Parse("22222222-2222-4222-8222-222222222222");

    private static int _nextSeasonNumber = 9000;

    private readonly IntegrationTestsFixture _fixture;
    private readonly List<Guid> _createdSeasonIds = [];

    public sealed record SeededDagSeason(
        Guid SeasonId,
        int SeasonNumber,
        Guid Node1RootId,
        Guid Node2CraftMilestoneId,
        Guid Node3TappableBranchId,
        Guid Node4OrGatedId,
        Guid Node5CapstoneId
    );

    public sealed record SeededSimpleSeason(
        Guid SeasonId,
        int SeasonNumber,
        Guid RootChallengeId,
        Guid CapstoneChallengeId
    );

    public SeasonTestHelper(IntegrationTestsFixture fixture)
    {
        _fixture = fixture;
    }

    public static int NextSeasonNumber()
        => Interlocked.Increment(ref _nextSeasonNumber);

    public static Guid GetSeasonSlotGuid(Guid seasonId, byte slotIndex)
    {
        Span<byte> bytes = stackalloc byte[16];
        seasonId.TryWriteBytes(bytes);
        bytes[15] ^= (byte)(0x80 | slotIndex);

        return new Guid(bytes);
    }

    public async Task NotifySeasonDataUpdatedAsync(CancellationToken cancellationToken = default)
    {
        await _fixture.EventBus.PublishAsync("seasons", "seasons_data_updated", string.Empty, cancellationToken);
        await Task.Delay(100, cancellationToken);
    }

    public async Task DeactivateAllSeasonsAsync(CancellationToken cancellationToken = default)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        await earthDb.Seasons
            .Where(season => season.IsActive)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(season => season.IsActive, false)
                    .SetProperty(season => season.StartDate, (DateTimeOffset?)null)
                    .SetProperty(season => season.EndDate, (DateTimeOffset?)null),
                cancellationToken);

        await NotifySeasonDataUpdatedAsync(cancellationToken);
    }

    public async Task ClearPlayerSeasonStateAsync(Guid profileId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        await earthDb.PlayerSeasonProgresses
            .Where(progress => progress.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.PlayerChallengeProgresses
            .Where(progress => progress.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<NewSeasonNotificationTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<FTUESeasonsTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<OOBESeasonChallengeSelectedTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeProgressTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);

        await earthDb.Tokens
            .OfType<ChallengeCompleteTokenEF>()
            .Where(token => token.ProfileId == profileId)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<SeededDagSeason> SeedStandardDagSeasonAsync(
        bool isActive = true,
        DateTimeOffset? endDate = null,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var seasonId = Guid.CreateVersion7();
        var seasonNumber = NextSeasonNumber();

        var node1Id = Guid.CreateVersion7();
        var node2Id = Guid.CreateVersion7();
        var node3Id = Guid.CreateVersion7();
        var node4Id = Guid.CreateVersion7();
        var node5Id = Guid.CreateVersion7();

        var season = new SeasonEF
        {
            Id = seasonId,
            SeasonNumber = seasonNumber,
            IsActive = isActive,
            StartDate = isActive ? now.AddHours(-1) : null,
            EndDate = isActive ? (endDate ?? now.AddDays(14)) : null,
            Version = 1,
            ExclusiveRewards = new Rewards(
                Rubies: 50,
                ExperiencePoints: 500,
                Level: null,
                Items: new Dictionary<Guid, int> { [RewardItemId] = 2 },
                Buildplates: [],
                Challenges: [],
                PersonaItems: [TestCapstonePersonaId]
            ),
            Challenges =
            [
                new ChallengeDefinitionEF
                {
                    Id = node1Id,
                    SeasonId = seasonId,
                    Order = 1,
                    TotalThreshold = 2,
                    ObjectiveType = ObjectiveTypeEF.TappableCollected,
                    PrerequisiteIds = [],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    Rewards = new Rewards(
                        Rubies: 10,
                        ExperiencePoints: 100,
                        Level: null,
                        Items: new Dictionary<Guid, int> { [RewardItemId] = 3 },
                        Buildplates: [],
                        Challenges: [],
                        PersonaItems: []
                    ),
                },
                new ChallengeDefinitionEF
                {
                    Id = node2Id,
                    SeasonId = seasonId,
                    Order = 3,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.CraftItem,
                    ObjectiveTarget = CraftOutputRedstoneDustId,
                    PrerequisiteIds = [node1Id],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    Rewards = new Rewards(
                        Rubies: 15,
                        ExperiencePoints: 0,
                        Level: null,
                        Items: [],
                        Buildplates: [],
                        Challenges: [],
                        PersonaItems: [TestMilestonePersonaId]
                    ),
                },
                new ChallengeDefinitionEF
                {
                    Id = node3Id,
                    SeasonId = seasonId,
                    Order = 5,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.TappableCollected,
                    PrerequisiteIds = [node1Id],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    Rewards = new Rewards(
                        Rubies: 20,
                        ExperiencePoints: 0,
                        Level: null,
                        Items: [],
                        Buildplates: [],
                        Challenges: [],
                        PersonaItems: []
                    ),
                },
                new ChallengeDefinitionEF
                {
                    Id = node4Id,
                    SeasonId = seasonId,
                    Order = 7,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.TappableCollected,
                    PrerequisiteIds = [node2Id, node3Id],
                    PrerequisiteLogicalCondition = LogicalConditionEF.Or,
                    Rewards = new Rewards(
                        Rubies: 25,
                        ExperiencePoints: 0,
                        Level: null,
                        Items: [],
                        Buildplates: [],
                        Challenges: [],
                        PersonaItems: []
                    ),
                },
                new ChallengeDefinitionEF
                {
                    Id = node5Id,
                    SeasonId = seasonId,
                    Order = 10,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.SeasonCapstone,
                    PrerequisiteIds = [node2Id, node4Id],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    IsFinalSeasonChallenge = true,
                    Rewards = new Rewards(
                        Rubies: 50,
                        ExperiencePoints: 500,
                        Level: null,
                        Items: new Dictionary<Guid, int> { [RewardItemId] = 2 },
                        Buildplates: [],
                        Challenges: [],
                        PersonaItems: [TestCapstonePersonaId]
                    ),
                },
            ],
        };

        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        if (isActive)
        {
            await earthDb.Seasons
                .Where(existing => existing.IsActive)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(existing => existing.IsActive, false)
                        .SetProperty(existing => existing.StartDate, (DateTimeOffset?)null)
                        .SetProperty(existing => existing.EndDate, (DateTimeOffset?)null),
                    cancellationToken);
        }

        earthDb.Seasons.Add(season);
        await earthDb.SaveChangesAsync(cancellationToken);
        _createdSeasonIds.Add(seasonId);

        await NotifySeasonDataUpdatedAsync(cancellationToken);

        return new SeededDagSeason(seasonId, seasonNumber, node1Id, node2Id, node3Id, node4Id, node5Id);
    }

    public async Task<SeededSimpleSeason> SeedSimpleSeasonAsync(
        bool isActive = true,
        DateTimeOffset? endDate = null,
        ObjectiveTypeEF rootObjective = ObjectiveTypeEF.TappableCollected,
        Guid? rootTarget = null,
        int rootThreshold = 1,
        CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        var seasonId = Guid.CreateVersion7();
        var seasonNumber = NextSeasonNumber();
        var rootId = Guid.CreateVersion7();
        var capstoneId = Guid.CreateVersion7();

        var season = new SeasonEF
        {
            Id = seasonId,
            SeasonNumber = seasonNumber,
            IsActive = isActive,
            StartDate = isActive ? now.AddHours(-1) : null,
            EndDate = isActive ? (endDate ?? now.AddDays(14)) : null,
            Version = 1,
            Challenges =
            [
                new ChallengeDefinitionEF
                {
                    Id = rootId,
                    SeasonId = seasonId,
                    Order = 1,
                    TotalThreshold = rootThreshold,
                    ObjectiveType = rootObjective,
                    ObjectiveTarget = rootTarget,
                    PrerequisiteIds = [],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    Rewards = new Rewards(Rubies: 10, ExperiencePoints: 50, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: []),
                },
                new ChallengeDefinitionEF
                {
                    Id = capstoneId,
                    SeasonId = seasonId,
                    Order = 4,
                    TotalThreshold = 1,
                    ObjectiveType = ObjectiveTypeEF.SeasonCapstone,
                    PrerequisiteIds = [rootId],
                    PrerequisiteLogicalCondition = LogicalConditionEF.And,
                    IsFinalSeasonChallenge = true,
                    Rewards = new Rewards(Rubies: 30, ExperiencePoints: 100, Level: null, Items: [], Buildplates: [], Challenges: [], PersonaItems: [TestCapstonePersonaId]),
                },
            ],
        };

        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        if (isActive)
        {
            await earthDb.Seasons
                .Where(existing => existing.IsActive)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(existing => existing.IsActive, false)
                        .SetProperty(existing => existing.StartDate, (DateTimeOffset?)null)
                        .SetProperty(existing => existing.EndDate, (DateTimeOffset?)null),
                    cancellationToken);
        }

        earthDb.Seasons.Add(season);
        await earthDb.SaveChangesAsync(cancellationToken);
        _createdSeasonIds.Add(seasonId);

        await NotifySeasonDataUpdatedAsync(cancellationToken);

        return new SeededSimpleSeason(seasonId, seasonNumber, rootId, capstoneId);
    }

    public async Task ActivateSeasonAsync(Guid seasonId, DateTimeOffset? endDate = null, CancellationToken cancellationToken = default)
    {
        var now = DateTimeOffset.UtcNow;
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);

        await earthDb.Seasons
            .Where(season => season.IsActive && season.Id != seasonId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(season => season.IsActive, false)
                    .SetProperty(season => season.StartDate, (DateTimeOffset?)null)
                    .SetProperty(season => season.EndDate, (DateTimeOffset?)null),
                cancellationToken);

        await earthDb.Seasons
            .Where(season => season.Id == seasonId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(season => season.IsActive, true)
                    .SetProperty(season => season.StartDate, now.AddHours(-1))
                    .SetProperty(season => season.EndDate, endDate ?? now.AddDays(14)),
                cancellationToken);

        await NotifySeasonDataUpdatedAsync(cancellationToken);
    }

    public async Task DeactivateSeasonAsync(Guid seasonId, CancellationToken cancellationToken = default)
    {
        await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
        await earthDb.Seasons
            .Where(season => season.Id == seasonId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(season => season.IsActive, false)
                    .SetProperty(season => season.StartDate, (DateTimeOffset?)null)
                    .SetProperty(season => season.EndDate, (DateTimeOffset?)null),
                cancellationToken);

        await NotifySeasonDataUpdatedAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await ClearPlayerSeasonStateAsync(_fixture.ProfileId);

        if (_createdSeasonIds.Count > 0)
        {
            await using var earthDb = EarthDbContext.CreateFromConnection(_fixture.EarthConnectionString);
            await earthDb.Seasons
                .Where(season => _createdSeasonIds.Contains(season.Id))
                .ExecuteDeleteAsync();
        }

        await NotifySeasonDataUpdatedAsync();
    }
}
