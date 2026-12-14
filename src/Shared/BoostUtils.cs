using System.Diagnostics;
using Solace.Db.Earth.Models.Player;
using Solace.StaticData;

using CICIBIEActivation = Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectActivation;
using CICIBIEType = Solace.StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType;

namespace Solace.Common.Utils;

internal static class BoostUtils
{
    internal sealed record ActiveBoostWithInfo(
        Guid InstanceId,
        Guid ItemId,
        DateTimeOffset StartTime,
        TimeSpan Duration,
        Catalog.ItemsCatalogR.Item.BoostInfoR BoostInfo
    )
    {
        public DateTimeOffset EndTime => StartTime + Duration;
    }

    public static bool TryParseNfcBoostEffectType(Catalog.NFCBoostsCatalogR.Effect effect, out CICIBIEType effectType)
    {
        switch (effect.Type)
        {
            case "ItemExperiencePoints":
                effectType = effect.ItemScenarios is not null && effect.ItemScenarios.Any(scenario => string.Equals(scenario, "Encounter", StringComparison.OrdinalIgnoreCase))
                    ? CICIBIEType.ADVENTURE_XP
                    : CICIBIEType.ITEM_XP;
                return true;
            case "CraftingSpeed":
                effectType = CICIBIEType.CRAFTING;
                return true;
            case "PlayerDefense":
                effectType = CICIBIEType.DEFENSE;
                return true;
            case "FoodHealth":
                effectType = CICIBIEType.EATING;
                return true;
            case "Health":
                effectType = CICIBIEType.HEALING;
                return true;
            case "MaximumPlayerHealth":
                effectType = CICIBIEType.HEALTH;
                return true;
            case "BlockDamage":
                effectType = CICIBIEType.MINING_SPEED;
                return true;
            case "RetainBackpack":
                effectType = CICIBIEType.RETENTION_BACKPACK;
                return true;
            case "RetainHotbar":
                effectType = CICIBIEType.RETENTION_HOTBAR;
                return true;
            case "RetainExperiencePoints":
                effectType = CICIBIEType.RETENTION_XP;
                return true;
            case "SmeltingFuelIntensity":
                effectType = CICIBIEType.SMELTING;
                return true;
            case "AttackDamage":
                effectType = CICIBIEType.STRENGTH;
                return true;
            case "TappableInteractionRadius":
                effectType = CICIBIEType.TAPPABLE_RADIUS;
                return true;
            default:
                return Enum.TryParse(effect.Type, ignoreCase: true, out effectType);
        }
    }

    public static Catalog.ItemsCatalogR.Item.BoostInfoR? TryCreateMiniFigBoostInfo(Catalog.NFCBoostsCatalogR.NFCBoost nfcBoost)
    {
        if (nfcBoost.BoostMetadata is null)
        {
            return null;
        }

        var effects = new List<Catalog.ItemsCatalogR.Item.BoostEffect>(nfcBoost.BoostMetadata.Effects.Length);
        foreach (var effect in nfcBoost.BoostMetadata.Effects)
        {
            if (!TryParseNfcBoostEffectType(effect, out var effectType))
            {
                continue;
            }

            if (!Enum.TryParse<CICIBIEActivation>(effect.Activation, ignoreCase: true, out var effectActivation))
            {
                continue;
            }

            effects.Add(new Catalog.ItemsCatalogR.Item.BoostEffect(
                effectType,
                effect.Value is null ? 0 : (int)double.Round(effect.Value.Value),
                effect.Items ?? [],
                effectActivation
            ));
        }

        return new Catalog.ItemsCatalogR.Item.BoostInfoR(
            nfcBoost.BoostMetadata.Name,
            nfcBoost.BoostMetadata.Level,
            Catalog.ItemsCatalogR.Item.BoostInfoType.POTION,
            nfcBoost.BoostMetadata.CanBeRemoved,
            0,
            string.Equals(nfcBoost.BoostMetadata.Scenario, "Death", StringComparison.OrdinalIgnoreCase),
            [.. effects]
        );
    }

    public static IReadOnlyCollection<ActiveBoostWithInfo> GetActiveBoostsWithInfo(BoostsEF boosts, DateTimeOffset currentTime, Catalog catalog)
    {
        Dictionary<string, ActiveBoostWithInfo> activeBoostsInfo = [with(StringComparer.Ordinal)];

        foreach (var activeBoost in boosts.ActiveBoosts)
        {
            if (activeBoost is null || activeBoost.StartTime + activeBoost.Duration <= currentTime)
            {
                continue;
            }

            var item = catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
            if (item?.BoostInfo is null)
            {
                continue;
            }

            MergeBoostInfo(activeBoostsInfo, new ActiveBoostWithInfo(activeBoost.InstanceId, activeBoost.ItemId, activeBoost.StartTime, activeBoost.Duration, item.BoostInfo));
        }

        foreach (var activeMiniFig in boosts.ActiveMiniFigs)
        {
            if (activeMiniFig is null || activeMiniFig.StartTime + activeMiniFig.Duration <= currentTime)
            {
                continue;
            }

            if (!catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost))
            {
                continue;
            }

            var boostInfo = TryCreateMiniFigBoostInfo(nfcBoost);
            if (boostInfo is null)
            {
                continue;
            }

            MergeBoostInfo(activeBoostsInfo, new ActiveBoostWithInfo(activeMiniFig.InstanceId, MiniFigIdTranslator.ToGuid(nfcBoost.Id), activeMiniFig.StartTime, activeMiniFig.Duration, boostInfo));
        }

        return activeBoostsInfo.Values;
    }

    private static void MergeBoostInfo(Dictionary<string, ActiveBoostWithInfo> activeBoostsInfo, ActiveBoostWithInfo candidate)
    {
        if (activeBoostsInfo.TryGetValue(candidate.BoostInfo.Name, out var existing))
        {
            var existingLevel = existing.BoostInfo.Level ?? 0;
            var candidateLevel = candidate.BoostInfo.Level ?? 0;

            if (existingLevel > candidateLevel)
            {
                return;
            }

            if (existingLevel == candidateLevel && existing.EndTime >= candidate.EndTime)
            {
                return;
            }
        }

        activeBoostsInfo[candidate.BoostInfo.Name] = candidate;
    }

    public static IEnumerable<Catalog.ItemsCatalogR.Item.BoostEffect> GetActiveEffects(BoostsEF boosts, DateTimeOffset currentTime, Catalog catalog)
    {
        foreach (var activeBoostInfo in GetActiveBoostsWithInfo(boosts, currentTime, catalog))
        {
            foreach (var effect in activeBoostInfo.BoostInfo.Effects
                .Where(effect => effect.Activation switch
                {
                    CICIBIEActivation.INSTANT => false,
                    CICIBIEActivation.TRIGGERED => true,
                    CICIBIEActivation.TIMED => true,
                    _ => throw new UnreachableException(),
                }))
            {
                yield return effect;
            }
        }
    }

    internal sealed record StatModiferValues(
        int MaxPlayerHealthMultiplier,
        int AttackMultiplier,
        int DefenseMultiplier,
        int FoodMultiplier,
        int MiningSpeedMultiplier,
        int CraftingSpeedMultiplier,
        int SmeltingSpeedMultiplier,
        int TappableInteractionRadiusExtraMeters,
        bool KeepHotbar,
        bool KeepInventory,
        bool KeepXp
    );

    public static StatModiferValues GetActiveStatModifiers(BoostsEF boosts, DateTimeOffset currentTime, Catalog catalog)
    {
        var maxPlayerHealth = 0;
        var attackMultiplier = 0;
        var defenseMultiplier = 0;
        var foodMultiplier = 0;
        var miningSpeedMultiplier = 0;
        var craftingMultiplier = 0;
        var smeltingMultiplier = 0;
        var tappableInteractionRadius = 0;
        var keepHotbar = false;
        var keepInventory = false;
        var keepXp = false;

        foreach (var effect in GetActiveEffects(boosts, currentTime, catalog))
        {
            switch (effect.Type)
            {
                case CICIBIEType.HEALTH:
                    maxPlayerHealth += effect.Value;
                    break;
                case CICIBIEType.STRENGTH:
                    attackMultiplier += effect.Value;
                    break;
                case CICIBIEType.DEFENSE:
                    defenseMultiplier += effect.Value;
                    break;
                case CICIBIEType.EATING:
                    foodMultiplier += effect.Value;
                    break;
                case CICIBIEType.MINING_SPEED:
                    miningSpeedMultiplier += effect.Value;
                    break;
                case CICIBIEType.CRAFTING:
                    craftingMultiplier += effect.Value;
                    break;
                case CICIBIEType.SMELTING:
                    smeltingMultiplier += effect.Value;
                    break;
                case CICIBIEType.TAPPABLE_RADIUS:
                    tappableInteractionRadius += effect.Value;
                    break;
                case CICIBIEType.RETENTION_HOTBAR:
                    keepHotbar = true;
                    break;
                case CICIBIEType.RETENTION_BACKPACK:
                    keepInventory = true;
                    break;
                case CICIBIEType.RETENTION_XP:
                    keepXp = true;
                    break;
            }
        }

        return new StatModiferValues(
            maxPlayerHealth,
            attackMultiplier,
            defenseMultiplier,
            foodMultiplier,
            miningSpeedMultiplier,
            craftingMultiplier,
            smeltingMultiplier,
            tappableInteractionRadius,
            keepHotbar,
            keepInventory,
            keepXp
        );
    }

    public static int GetMaxPlayerHealth(BoostsEF boosts, DateTimeOffset currentTime, Catalog catalog)
        => 20 + 20 * GetActiveStatModifiers(boosts, currentTime, catalog).MaxPlayerHealthMultiplier / 100;
}
