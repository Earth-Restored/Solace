using Solace.Buildplate.Model;

namespace Solace.ApiServer.Features.EnvironmentSettings;

internal static class EnvironmentSettingsDefaults
{
    public const int DefaultCrystalSlotCap = 3;

    public static int GetCrystalDurationMinutes(AdventureRarity rarity)
        => rarity switch
        {
            AdventureRarity.COMMON => 10,
            AdventureRarity.UNCOMMON => 10,
            AdventureRarity.RARE => 10,
            AdventureRarity.EPIC => 10,
            AdventureRarity.LEGENDARY => 10,
            AdventureRarity.OOBE => 10,
            _ => 10,
        };
}
