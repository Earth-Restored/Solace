using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.EnvironmentSettings;

internal sealed record FeatureFlags
{
    [JsonPropertyName("workshop_enabled")]
    public required bool WorkshopEnabled { get; init; }

    [JsonPropertyName("buildplates_enabled")]
    public required bool BuildplatesEnabled { get; init; }

    [JsonPropertyName("enable_ruby_purchasing")]
    public required bool EnableRubyPurchasing { get; init; }

    [JsonPropertyName("commerce_enabled")]
    public required bool CommerceEnabled { get; init; }

    [JsonPropertyName("full_logging_enabled")]
    public required bool FullLoggingEnabled { get; init; }

    [JsonPropertyName("challenges_enabled")]
    public required bool ChallengesEnabled { get; init; }

    [JsonPropertyName("craftingv2_enabled")]
    public required bool CraftingV2Enabled { get; init; }

    [JsonPropertyName("smeltingv2_enabled")]
    public required bool SmeltingV2Enabled { get; init; }

    [JsonPropertyName("inventory_item_boosts_enabled")]
    public required bool InventoryItemBoostsEnabled { get; init; }

    [JsonPropertyName("player_health_enabled")]
    public required bool PlayerHealthEnabled { get; init; }

    [JsonPropertyName("minifigs_enabled")]
    public required bool MinifigsEnabled { get; init; }

    // boosts
    [JsonPropertyName("potions_enabled")]
    public required bool PotionsEnabled { get; init; }

    [JsonPropertyName("social_link_launch_enabled")]
    public required bool SocialLinkLaunchEnabled { get; init; }

    [JsonPropertyName("social_link_share_enabled")]
    public required bool SocialLinkShareEnabled { get; init; }

    [JsonPropertyName("encoded_join_enabled")]
    public required bool EncodedJoinEnabled { get; init; }

    [JsonPropertyName("adventure_crystals_enabled")]
    public required bool AdventureCrystalsEnabled { get; init; }

    [JsonPropertyName("item_limits_enabled")]
    public required bool ItemLimitsEnabled { get; init; }

    [JsonPropertyName("adventure_crystals_ftue_enabled")]
    public required bool AdventureCrystalsFtueEnabled { get; init; }

    [JsonPropertyName("expire_crystals_on_cleanup_enabled")]
    public required bool ExpireCrystalsOnCleanupEnabled { get; init; }

    [JsonPropertyName("challenges_v2_enabled")]
    public required bool ChallengesV2Enabled { get; init; }

    [JsonPropertyName("player_journal_enabled")]
    public required bool PlayerJournalEnabled { get; init; }

    [JsonPropertyName("player_stats_enabled")]
    public required bool PlayerStatsEnabled { get; init; }

    [JsonPropertyName("activity_log_enabled")]
    public required bool ActivityLogEnabled { get; init; }

    [JsonPropertyName("seasons_enabled")]
    public required bool SeasonsEnabled { get; init; }

    [JsonPropertyName("daily_login_enabled")]
    public required bool DailyLoginEnabled { get; init; }

    [JsonPropertyName("store_pdp_enabled")]
    public required bool StorePdpEnabled { get; init; }

    [JsonPropertyName("hotbar_stacksplitting_enabled")]
    public required bool HotbarStacksplittingEnabled { get; init; }

    [JsonPropertyName("fancy_rewards_screen_enabled")]
    public required bool FancyRewardsScreenEnabled { get; init; }

    [JsonPropertyName("async_ecs_dispatcher")]
    public required bool AsyncEcsDispatcher { get; init; }

    [JsonPropertyName("adventure_oobe_enabled")]
    public required bool AdventureOobeEnabled { get; init; }

    [JsonPropertyName("tappable_oobe_enabled")]
    public required bool TappableOobeEnabled { get; init; }

    [JsonPropertyName("map_permission_oobe_enabled")]
    public required bool MapPermissionOobeEnabled { get; init; }

    [JsonPropertyName("journal_oobe_enabled")]
    public required bool JournalOobeEnabled { get; init; }

    [JsonPropertyName("freedom_oobe_enabled")]
    public required bool FreedomOobeEnabled { get; init; }

    [JsonPropertyName("challenge_oobe_enabled")]
    public required bool ChallengeOobeEnabled { get; init; }

    [JsonPropertyName("level_rewards_v2_enabled")]
    public required bool LevelRewardsV2Enabled { get; init; }

    [JsonPropertyName("content_driven_season_assets")]
    public required bool ContentDrivenSeasonAssets { get; init; }

    [JsonPropertyName("paid_earned_rubies_enabled")]
    public required bool PaidEarnedRubiesEnabled { get; init; }
}
