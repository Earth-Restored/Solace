package earthrestored.solace.buildplate.connector.model;

import org.jetbrains.annotations.Nullable;

import java.util.List;
import java.util.Map;

public record PlayerDisconnectedResponse(
		@Nullable Long buildplatesStreamVersion,
		@Nullable Long challengesStreamVersion,
		@Nullable Long profilesStreamVersion,
		@Nullable Long craftingStreamVersion,
		@Nullable Long inventoryStreamVersion,
		@Nullable Long smeltingStreamVersion,
		@Nullable Long tokensStreamVersion,
		@Nullable List<RewardSummaryItem> rewardSummary,
		@Nullable Map<String, Integer> collectedItems,
		@Nullable List<ChestRewardItem> adventureChestRewards,
		Integer adventureChestRarity,
		@Nullable List<String> rewardedTokens,
		@Nullable List<String> brokenBlocks,
		Boolean hasDied,
		@Nullable Integer mobsKilledXp,
		@Nullable Integer boostBonusXp) {
	public record RewardSummaryItem(
			int type,
			int amount,
			String itemUuid) {
	}

	public record ChestRewardItem(
			String itemUuid,
			int count) {
	}
}
