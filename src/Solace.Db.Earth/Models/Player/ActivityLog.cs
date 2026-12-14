using System.Diagnostics.CodeAnalysis;
using Solace.Db.Earth.Models.Challenges;
using Solace.Db.Earth.Models.Common;

namespace Solace.Db.Earth.Models.Player;

#pragma warning disable MA0048 // File name must match type name
public abstract class ActivityLogEntryEF
{
    protected ActivityLogEntryEF()
    {
    }

    [SetsRequiredMembers]
    protected ActivityLogEntryEF(Guid accountId, DateTimeOffset timestamp)
    {
        ProfileId = accountId;
        Timestamp = timestamp;
    }

    public required Guid ProfileId { get; set; }

    public long EntryId { get; set; }

    public required DateTimeOffset Timestamp { get; init; }

    public ProfileEF Profile { get; set; } = null!;
}

public abstract class RewardedActivityLogEntryEF : ActivityLogEntryEF
{
    protected RewardedActivityLogEntryEF()
        : base()
    {
        Rewards = null!;
    }

    [SetsRequiredMembers]
    protected RewardedActivityLogEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards)
        : base(accountId, timestamp)
    {
        Rewards = rewards;
    }

    public Rewards Rewards { get; init; }
}

public sealed class LevelUpEntryEF : ActivityLogEntryEF
{
    private LevelUpEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public LevelUpEntryEF(Guid accountId, DateTimeOffset timestamp, int level)
        : base(accountId, timestamp)
    {
        Level = level;
    }

    public int Level { get; init; }
}

public sealed class TappableEntryEF : RewardedActivityLogEntryEF
{
    private TappableEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public TappableEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards)
        : base(accountId, timestamp, rewards)
    {
    }
}

public sealed class JournalItemUnlockedEntryEF : ActivityLogEntryEF
{
    private JournalItemUnlockedEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public JournalItemUnlockedEntryEF(Guid accountId, DateTimeOffset timestamp, Guid itemId)
        : base(accountId, timestamp)
    {
        ItemId = itemId;
    }

    public Guid ItemId { get; init; }
}

public sealed class CraftingCompletedEntryEF : RewardedActivityLogEntryEF
{
    private CraftingCompletedEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public CraftingCompletedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards)
        : base(accountId, timestamp, rewards)
    {
    }
}

public sealed class SmeltingCompletedEntryEF : RewardedActivityLogEntryEF
{
    private SmeltingCompletedEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public SmeltingCompletedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards)
        : base(accountId, timestamp, rewards)
    {
    }
}

public sealed class BoostActivatedEntryEF : ActivityLogEntryEF
{
    private BoostActivatedEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public BoostActivatedEntryEF(Guid accountId, DateTimeOffset timestamp, Guid itemId)
        : base(accountId, timestamp)
    {
        ItemId = itemId;
    }

    public Guid ItemId { get; init; }
}

public sealed class ChallengeCompletedEntryEF : RewardedActivityLogEntryEF
{
    private ChallengeCompletedEntryEF()
         : base()
    {
    }

    [SetsRequiredMembers]
    public ChallengeCompletedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards, Guid challengeId, ChallengeDurationEF duration)
        : base(accountId, timestamp, rewards)
    {
        ChallengeId = challengeId;
        Duration = duration;
    }

    [SetsRequiredMembers]
    public ChallengeCompletedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards, Guid challengeId, ChallengeDurationEF duration, int order, bool isFinalSeasonChallenge)
        : base(accountId, timestamp, rewards)
    {
        ChallengeId = challengeId;
        Duration = duration;
        Order = order;
        IsFinalSeasonChallenge = isFinalSeasonChallenge;
    }

    public Guid ChallengeId { get; init; }

    public ChallengeDurationEF Duration { get; init; }

    public int? Order { get; init; }

    public bool? IsFinalSeasonChallenge { get; init; }
}

public sealed class AdventurePlayedEntryEF : RewardedActivityLogEntryEF
{
    private AdventurePlayedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public AdventurePlayedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards, string? gameplayMode = null)
        : base(accountId, timestamp, rewards)
    {
        GameplayMode = gameplayMode;
    }

    public string? GameplayMode { get; init; }
}

public sealed class PlayerDiedEntryEF : ActivityLogEntryEF
{
    private PlayerDiedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public PlayerDiedEntryEF(Guid accountId, DateTimeOffset timestamp)
        : base(accountId, timestamp)
    {
    }
}

public sealed class CollectionGoalCompletedEntryEF : RewardedActivityLogEntryEF
{
    private CollectionGoalCompletedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public CollectionGoalCompletedEntryEF(Guid accountId, DateTimeOffset timestamp, Rewards rewards)
        : base(accountId, timestamp, rewards)
    {
    }
}

public sealed class BoostMiniActivatedEntryEF : ActivityLogEntryEF
{
    private BoostMiniActivatedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public BoostMiniActivatedEntryEF(Guid accountId, DateTimeOffset timestamp, Guid itemId)
        : base(accountId, timestamp)
    {
        ItemId = itemId;
    }

    public Guid ItemId { get; init; }
}

public sealed class AdventureCrystalActivatedEntryEF : ActivityLogEntryEF
{
    private AdventureCrystalActivatedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public AdventureCrystalActivatedEntryEF(Guid accountId, DateTimeOffset timestamp)
        : base(accountId, timestamp)
    {
    }
}

public sealed class BuildplateSharedEntryEF : ActivityLogEntryEF
{
    private BuildplateSharedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public BuildplateSharedEntryEF(Guid accountId, DateTimeOffset timestamp)
        : base(accountId, timestamp)
    {
    }
}

public sealed class SharedBuildplateViewedEntryEF : ActivityLogEntryEF
{
    private SharedBuildplateViewedEntryEF()
        : base()
    {
    }

    [SetsRequiredMembers]
    public SharedBuildplateViewedEntryEF(Guid accountId, DateTimeOffset timestamp)
        : base(accountId, timestamp)
    {
    }
}
#pragma warning restore MA0048 // File name must match type name
