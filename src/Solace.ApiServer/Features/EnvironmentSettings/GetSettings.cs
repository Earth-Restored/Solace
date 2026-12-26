using Immediate.Apis.Shared;
using Immediate.Handlers.Shared;
using Solace.ApiServer.Utils;
using Solace.Buildplate.Model;

namespace Solace.ApiServer.Features.EnvironmentSettings;

[Handler]
[MapGet("settings")]
[MapGroup<ApiV1Group>]
internal static partial class GetSettings
{
    private static readonly EarthApiResponse<SettingsResponse> CachedResponse = new(new()
    {
        EncounterInteractionRadius = 40,
        TappableInteractionRadius = TappablesManager.BASE_TAPPABLE_INTERACTION_RADIUS_METERS,
        TappableVisibleRadius = -5,
        TargetPossibleTappables = 100,
        Tile0 = 10537,
        SlowRequestTimeout = 3500,
        CullingRadius = 50,
        CommonTapCount = 3,
        RareTapCount = 5,
        EpicTapCount = 7,
        SpeedWarningCooldown = 3600,
        MinTappablesRequiredPerTile = 22,
        TargetActiveTappables = 30,
        TappableCullingRadius = 500,
        RequestWarningTimeout = 10000,
        SpeedWarningThreshold = 11.176f,
        AsaAnchorMaxPlaneHeightThreshold = 0.5f,
        MaxAnnouncementsCount = 0,
        RemoveThisLater = 23,
        CrystalSlotCap = EnvironmentSettingsDefaults.DefaultCrystalSlotCap,
        CrystalUncommonDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.UNCOMMON),
        CrystalRareDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.RARE),
        CrystalEpicDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.EPIC),
        CrystalCommonDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.COMMON),
        CrystalLegendaryDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.LEGENDARY),
        CrystalOobeDuration = EnvironmentSettingsDefaults.GetCrystalDurationMinutes(AdventureRarity.OOBE),
        MaximumPersonalTimedChallenges = 3,
        MaximumPersonalContinuousChallenges = 3,
    });

    internal readonly record struct Query;

    private static ValueTask<EarthApiResponse<SettingsResponse>> HandleAsync(
        Query query,
        CancellationToken cancellationToken)
    {
        _ = (query, cancellationToken);
        return ValueTask.FromResult(CachedResponse);
    }
}
