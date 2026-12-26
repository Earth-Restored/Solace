using Solace.ApiServer.Utils;
using Solace.Db.Earth.Models.Player;

namespace Solace.ApiServer.Features.Boosts;

internal static class BoostsHelpers
{
    public static readonly TimeSpan DefaultMiniFigCooldown = TimeSpan.FromHours(18);

    public static bool PruneBoostsAndUpdateProfile(BoostsEF boosts, ref int profileHealth, DateTimeOffset currentTime, StaticData.Catalog catalog)
    {
        var profileChanged = false;
        var prunedBoosts = boosts.Prune(currentTime).ToList();
        var prunedMiniFigs = boosts.PruneMiniFigs(currentTime).ToList();

        if (prunedBoosts.Any(activeBoost =>
            {
                var item = catalog.ItemsCatalog.GetItem(activeBoost.ItemId);
                return item?.BoostInfo?.Effects.Any(effect => effect.Type is StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true;
            })
            || prunedMiniFigs.Any(activeMiniFig =>
            catalog.NfcBoostsCatalog.MiniFigs.TryGetValue(activeMiniFig.ProductId, out var nfcBoost)
            && Common.Utils.BoostUtils.TryCreateMiniFigBoostInfo(nfcBoost)?.Effects.Any(effect => effect.Type is StaticData.Catalog.ItemsCatalogR.Item.BoostEffectType.HEALTH) == true))
        {
            profileChanged = true;
        }

        var maxPlayerHealth = Common.Utils.BoostUtils.GetMaxPlayerHealth(boosts, currentTime, catalog);
        if (profileHealth > maxPlayerHealth)
        {
            profileHealth = maxPlayerHealth;
            profileChanged = true;
        }

        return profileChanged;
    }

    public static Rewards? TryCreateMiniFigRewards(StaticData.Catalog.NFCBoostsCatalogR.Rewards? staticRewards)
    {
        if (staticRewards is null)
        {
            return null;
        }

        var hasAny = staticRewards.Rubies is > 0
            || staticRewards.ExperiencePoints is > 0
            || staticRewards.Inventory is { Length: > 0 }
            || staticRewards.Buildplates is { Length: > 0 }
            || staticRewards.PersonaItems is { Length: > 0 };

        if (!hasAny)
        {
            return null;
        }

        var rewards = new Rewards();
        if (staticRewards.Rubies is > 0)
        {
            rewards.AddRubies(staticRewards.Rubies.Value);
        }

        if (staticRewards.ExperiencePoints is > 0)
        {
            rewards.AddExperiencePoints(staticRewards.ExperiencePoints.Value);
        }

        if (staticRewards.Inventory is not null)
        {
            foreach (var item in staticRewards.Inventory)
            {
                rewards.AddItem(item.Id, item.Amount);
            }
        }

        if (staticRewards.Buildplates is not null)
        {
            foreach (var buildplateId in staticRewards.Buildplates)
            {
                rewards.AddBuildplate(buildplateId);
            }
        }

        if (staticRewards.PersonaItems is not null)
        {
            foreach (var personaItemId in staticRewards.PersonaItems)
            {
                rewards.AddPersonaItem(personaItemId);
            }
        }

        return rewards;
    }
}
