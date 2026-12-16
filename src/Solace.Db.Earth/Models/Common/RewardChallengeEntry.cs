using Solace.Common;

namespace Solace.Db.Earth.Models.Common;

public sealed record RewardChallengeEntry(
    Guid ChallengeId,
    RarityEF Rarity,
    Guid? ChallengeToRemoveId = null
) : ICloneable<RewardChallengeEntry>
{
    public RewardChallengeEntry DeepCopy()
        => this;
}
