using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Solace.ApiServer.Utils;

namespace Solace.ApiServer.Features.EnvironmentSettings;

[Handler]
[MapGet("features")]
[MapGroup<ApiV1Group>]
internal static partial class GetFeatures
{
    private static readonly EarthApiResponse<FeatureFlags> CachedResponse = new(new()
    {
        WorkshopEnabled = true,
        BuildplatesEnabled = true,
        EnableRubyPurchasing = true,
        CommerceEnabled = true,
        FullLoggingEnabled = true,
        ChallengesEnabled = true,
        CraftingV2Enabled = true,
        SmeltingV2Enabled = true,
        InventoryItemBoostsEnabled = true,
        PlayerHealthEnabled = true,
        MinifigsEnabled = true,
        PotionsEnabled = true,
        SocialLinkLaunchEnabled = true,
        SocialLinkShareEnabled = true,
        EncodedJoinEnabled = true,
        AdventureCrystalsEnabled = true,
        ItemLimitsEnabled = true,
        AdventureCrystalsFtueEnabled = true,
        ExpireCrystalsOnCleanupEnabled = true,
        ChallengesV2Enabled = true,
        PlayerJournalEnabled = true,
        PlayerStatsEnabled = true,
        ActivityLogEnabled = true,
        SeasonsEnabled = true,
        DailyLoginEnabled = true,
        StorePdpEnabled = true,
        HotbarStacksplittingEnabled = true,
        FancyRewardsScreenEnabled = true,
        AsyncEcsDispatcher = true,
        AdventureOobeEnabled = true,
        TappableOobeEnabled = true,
        MapPermissionOobeEnabled = true,
        JournalOobeEnabled = true,
        FreedomOobeEnabled = true,
        ChallengeOobeEnabled = true,
        LevelRewardsV2Enabled = true,
        ContentDrivenSeasonAssets = true,
        PaidEarnedRubiesEnabled = true,
    });

    internal readonly record struct Query;

    private static ValueTask<EarthApiResponse<FeatureFlags>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return ValueTask.FromResult(CachedResponse);
    }
}
