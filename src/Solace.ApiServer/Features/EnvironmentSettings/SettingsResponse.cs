using System.Text.Json.Serialization;

namespace Solace.ApiServer.Features.EnvironmentSettings;

internal sealed class SettingsResponse
{
    [JsonPropertyName("encounterinteractionradius")]
    public required int EncounterInteractionRadius { get; init; }

    [JsonPropertyName("tappableinteractionradius")]
    public required int TappableInteractionRadius { get; init; }

    [JsonPropertyName("tappablevisibleradius")]
    public required int TappableVisibleRadius { get; init; }

    [JsonPropertyName("targetpossibletappables")]
    public required int TargetPossibleTappables { get; init; }

    [JsonPropertyName("tile0")]
    public required int Tile0 { get; init; }

    [JsonPropertyName("slowrequesttimeout")]
    public required int SlowRequestTimeout { get; init; }

    [JsonPropertyName("cullingradius")]
    public required int CullingRadius { get; init; }

    [JsonPropertyName("commontapcount")]
    public required int CommonTapCount { get; init; }

    [JsonPropertyName("epictapcount")]
    public required int EpicTapCount { get; init; }

    [JsonPropertyName("speedwarningcooldown")]
    public required int SpeedWarningCooldown { get; init; }

    [JsonPropertyName("mintappablesrequiredpertile")]
    public required int MinTappablesRequiredPerTile { get; init; }

    [JsonPropertyName("targetactivetappables")]
    public required int TargetActiveTappables { get; init; }

    [JsonPropertyName("tappablecullingradius")]
    public required int TappableCullingRadius { get; init; }

    [JsonPropertyName("raretapcount")]
    public required int RareTapCount { get; init; }

    [JsonPropertyName("requestwarningtimeout")]
    public required int RequestWarningTimeout { get; init; }

    [JsonPropertyName("speedwarningthreshold")]
    public required float SpeedWarningThreshold { get; init; }

    [JsonPropertyName("asaanchormaxplaneheightthreshold")]
    public required float AsaAnchorMaxPlaneHeightThreshold { get; init; }

    [JsonPropertyName("maxannouncementscount")]
    public required int MaxAnnouncementsCount { get; init; }

    [JsonPropertyName("removethislater")]
    public required int RemoveThisLater { get; init; }

    [JsonPropertyName("crystalslotcap")]
    public required int CrystalSlotCap { get; init; }

    [JsonPropertyName("crystaluncommonduration")]
    public required int CrystalUncommonDuration { get; init; }

    [JsonPropertyName("crystalrareduration")]
    public required int CrystalRareDuration { get; init; }

    [JsonPropertyName("crystalepicduration")]
    public required int CrystalEpicDuration { get; init; }

    [JsonPropertyName("crystalcommonduration")]
    public required int CrystalCommonDuration { get; init; }

    [JsonPropertyName("crystallegendaryduration")]
    public required int CrystalLegendaryDuration { get; init; }

    [JsonPropertyName("crystaloobeduration")]
    public required int CrystalOobeDuration { get; init; }

    [JsonPropertyName("maximumpersonaltimedchallenges")]
    public required int MaximumPersonalTimedChallenges { get; init; }

    [JsonPropertyName("maximumpersonalcontinuouschallenges")]
    public required int MaximumPersonalContinuousChallenges { get; init; }
}
