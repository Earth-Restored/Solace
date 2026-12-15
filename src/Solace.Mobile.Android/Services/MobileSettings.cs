using System.Text.Json.Serialization;

namespace Solace.Mobile.Android.Services;

public sealed class MobileSettings
{
    public string PostgresPassword { get; set; } = string.Empty;
    public string OidcClientSecret { get; set; } = string.Empty;
    public string OidcCertPassword { get; set; } = string.Empty;
    public string InitialAdminPassword { get; set; } = string.Empty;
    public string SkinPackEncryptionKey { get; set; } = "EarthRestoredCustomSkinPackKey01";
    public bool AcceptMinecraftEula { get; set; }
    public bool EnableBuildplates { get; set; }
    public int BuildplateMaxMemoryMb { get; set; } = JavaRuntimeManager.DefaultBuildplateMaxMemoryMb;
    public bool ResetDailyLoginStreakOnMissedDay { get; set; } = true;
    public double TappableChallengeDropChance { get; set; } = 0.2;
    public bool OnboardingCompleted { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter<UpdateChannel>))]
    public UpdateChannel UpdateChannel { get; set; } = UpdateChannel.Stable;
}
