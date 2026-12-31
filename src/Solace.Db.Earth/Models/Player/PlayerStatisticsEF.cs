namespace Solace.Db.Earth.Models.Player;

public sealed class PlayerStatisticsEF : IEntityWithId<Guid>
{
    public required Guid Id { get; set; }

    public ProfileEF Profile { get; set; } = null!;

    public long BlocksPlaced { get; set; }

    public long BlocksCollected { get; set; }

    public long Deaths { get; set; }

    public long ItemsCrafted { get; set; }

    public long ItemsSmelted { get; set; }

    public long ToolsBroken { get; set; }

    public long MobsKilled { get; set; }

    public long BuildplateSeconds { get; set; }

    public long SharedBuildplateViews { get; set; }

    public long AdventuresPlayed { get; set; }

    public long TappablesCollected { get; set; }

    public long MobsCollected { get; set; }

    public long ChallengesCompleted { get; set; }
}
