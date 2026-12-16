using System.Text.Json.Serialization;

namespace Solace.StaticData;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true
)]
[JsonSerializable(typeof(AdventuresConfig.AdventureBuildplatesFile))]
[JsonSerializable(typeof(AdventuresConfig.AdventureSpawnConfig))]
[JsonSerializable(typeof(Catalog.ItemEfficiencyCategoriesCatalogR.EfficiencyCategory[]))]
[JsonSerializable(typeof(Catalog.ItemJournalGroupsCatalogR.JournalGroup[]))]
[JsonSerializable(typeof(Catalog.ItemsCatalogR.Item[]))]
[JsonSerializable(typeof(Catalog.NFCBoostsCatalogR.NFCBoostsCatalogFile))]
[JsonSerializable(typeof(Catalog.RecipesCatalogR.RecipesCatalogFile))]
[JsonSerializable(typeof(EncountersConfig.EncounterConfig))]
[JsonSerializable(typeof(PlayerLevels.Level))]
[JsonSerializable(typeof(Playfab.Item), TypeInfoPropertyName = "PlayfabItem")]
[JsonSerializable(typeof(Playfab.Tab))]
[JsonSerializable(typeof(StaticBuidplateInfo))]
[JsonSerializable(typeof(TappablesConfig.TappableConfig))]
[JsonSerializable(typeof(ChallengesCatalog.SeasonDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.SeasonChallengeDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.JournalChallengeDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.DailyChallengeDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.TappableChallengeDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.DailyLoginChallengeDefinition))]
[JsonSerializable(typeof(ChallengesCatalog.DailyLoginChallengeDefinition[]))]
[JsonSerializable(typeof(ChallengesCatalog.SeasonTranslation))]
[JsonSerializable(typeof(ChallengesCatalog.ChallengeTranslation))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, ChallengesCatalog.SeasonTranslation>))]
[JsonSerializable(typeof(IReadOnlyDictionary<string, ChallengesCatalog.ChallengeTranslation>))]
[JsonSerializable(typeof(ChallengeRarity))]
[JsonSerializable(typeof(LogicalCondition))]
[JsonSerializable(typeof(ObjectiveType))]
[JsonSerializable(typeof(ChallengesCatalog.Rewards), TypeInfoPropertyName = "ChallengesRewards")]
[JsonSerializable(typeof(ChallengesCatalog.Rewards.RewardItem), TypeInfoPropertyName = "ChallengesRewardItem")]
[JsonSerializable(typeof(ChallengesCatalog.Rewards.RewardChallenge), TypeInfoPropertyName = "ChallengesRewardChallenge")]
[JsonSerializable(typeof(ChallengesCatalog.Rewards.RewardUtilityBlock), TypeInfoPropertyName = "ChallengesRewardUtilityBlock")]
internal sealed partial class AppJsonContext : JsonSerializerContext
{
}