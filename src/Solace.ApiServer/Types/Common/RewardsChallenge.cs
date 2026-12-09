using System.Text.Json.Serialization;

namespace Solace.ApiServer.Types.Common;

internal sealed record RewardsChallenge(
    Rarity Rarity,
    Guid ChallengeId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? ChallengeToRemoveId = null
);
