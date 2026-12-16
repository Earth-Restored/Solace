namespace Solace.Db.Earth.Models.Challenges;

public sealed class PlayerChallengeAssignmentEF
{
    public Guid InstanceId { get; set; }

    public Guid ProfileId { get; set; }
    public ProfileEF Profile { get; set; } = null!;

    public Guid ChallengeId { get; set; }
    public ChallengeDefinitionEF Challenge { get; set; } = null!;

    // Used for SignIn Day 1..7 -> Root SignIn instance.
    public Guid? ParentInstanceId { get; set; }

    // Daily batch ID or Daily Login cycle ID.
    public Guid GroupId { get; set; }

    public List<Guid> PrerequisiteInstanceIds { get; set; } = [];

    public ChallengeDurationEF Duration { get; set; }

    public int Order { get; set; }

    public int CurrentCount { get; set; }

    public ChallengeStateEF State { get; set; } = ChallengeStateEF.Active;

    public bool IsComplete { get; set; }

    public DateTimeOffset AssignedAt { get; set; }

    // Next UTC midnight for Daily; null for Tappable
    public DateTimeOffset? EndTimeUtc { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public DateTimeOffset? ClaimedAt { get; set; }
}
