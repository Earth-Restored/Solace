package earthrestored.solace.buildplate.connector.model;

import org.jetbrains.annotations.NotNull;
import org.jetbrains.annotations.Nullable;

public record CreateDimensionRequest(
		@NotNull String instanceId,
		@NotNull String serverDataBase64,
		boolean survival,
		boolean night,
		boolean saveEnabled,
		@NotNull InventoryType inventoryType,
		@Nullable AdventureDimensionConfig adventureConfig) {
	public record AdventureDimensionConfig(
			@Nullable String adventureId,
			@Nullable String rarity,
			@Nullable String chestRarity,
			@Nullable String adventureLogicJson,
			@Nullable Long shutdownTimeEpochMs) {
	}
}
