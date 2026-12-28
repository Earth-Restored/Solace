using Solace.Db.Earth.Models.Common;

namespace Solace.Db.Earth.Models.Player;

public sealed record TutorialTokenProperties(
    int? Version = null,
    int? RequiredTappables = null,
    string? Icon = null,
    RarityEF? Rarity = null
);
