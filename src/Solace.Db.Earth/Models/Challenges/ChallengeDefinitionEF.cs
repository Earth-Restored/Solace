using Solace.Db.Earth.Models.Common;

namespace Solace.Db.Earth.Models.Challenges;

public sealed class ChallengeDefinitionEF
{
    public Guid Id { get; set; }

    // Nullable for non-season challenges (Daily, Career, Tappable, Journal)
    public Guid? SeasonId { get; set; }
    public SeasonEF? Season { get; set; }

    public ChallengeCategoryEF Category { get; set; } = ChallengeCategoryEF.Season;

    public ChallengeDurationEF Duration { get; set; } = ChallengeDurationEF.Season;

    public ChallengeTypeEF Type { get; set; } = ChallengeTypeEF.Regular;

    // For journal challenges, holds the lowercase JournalGroup name (e.g. "chicken")
    // For daily/tappable challenges, holds the client category icon key ("building", "collection", "completion", "progression")
    public string? CategoryKey { get; set; }

    public RarityEF? Rarity { get; set; }

    public int Weight { get; set; } = 1;

    public bool IsEnabled { get; set; } = true;

    public Guid? ParentId { get; set; }

    public List<Guid> PrerequisiteIds { get; set; } = [];

    public LogicalConditionEF PrerequisiteLogicalCondition { get; set; } = LogicalConditionEF.And;

    // position - 0,1,2 - first row; 0 is reserved
    public int Order { get; set; }

    public int TotalThreshold { get; set; }

    public ObjectiveTypeEF ObjectiveType { get; set; }

    public Guid? ObjectiveTarget { get; set; }

    // Optional filter metadata for objectives (e.g. tappable type "tree"/"chest", item tag "common_mob", or fuel "fuel:charcoal")
    public string? ObjectiveMetadata { get; set; }

    public bool IsFinalSeasonChallenge { get; set; }

    public Rewards Rewards { get; set; } = new();
}
