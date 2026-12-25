using System.ComponentModel;
using System.Text.Json.Serialization;
using Solace.Db.Earth.Models.Common;

namespace Solace.ApiServer.Types.Common;

[JsonConverter(typeof(JsonStringEnumConverter<Rarity>))]
internal enum Rarity
{
    [JsonStringEnumMemberName("Common")] COMMON,
    [JsonStringEnumMemberName("Uncommon")] UNCOMMON,
    [JsonStringEnumMemberName("Rare")] RARE,
    [JsonStringEnumMemberName("Epic")] EPIC,
    [JsonStringEnumMemberName("Legendary")] LEGENDARY,
    [JsonStringEnumMemberName("oobe")] OOBE,
}

#pragma warning disable MA0048 // File name must match type name
internal static class RarityExtensions
#pragma warning restore MA0048 // File name must match type name
{
    extension(Rarity)
    {
        public static Rarity FromStaticData(StaticData.Catalog.ItemsCatalogR.ItemRarity rarity)
            => rarity switch
            {
                StaticData.Catalog.ItemsCatalogR.ItemRarity.COMMON => Rarity.COMMON,
                StaticData.Catalog.ItemsCatalogR.ItemRarity.UNCOMMON => Rarity.UNCOMMON,
                StaticData.Catalog.ItemsCatalogR.ItemRarity.RARE => Rarity.RARE,
                StaticData.Catalog.ItemsCatalogR.ItemRarity.EPIC => Rarity.EPIC,
                StaticData.Catalog.ItemsCatalogR.ItemRarity.LEGENDARY => Rarity.LEGENDARY,
                StaticData.Catalog.ItemsCatalogR.ItemRarity.OOBE => Rarity.OOBE,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(StaticData.Catalog.ItemsCatalogR.ItemRarity)),
            };

        public static Rarity FromTappable(Utils.TappablesManager.Tappable.RarityE rarity)
            => rarity switch
            {
                Utils.TappablesManager.Tappable.RarityE.COMMON => Rarity.COMMON,
                Utils.TappablesManager.Tappable.RarityE.UNCOMMON => Rarity.UNCOMMON,
                Utils.TappablesManager.Tappable.RarityE.RARE => Rarity.RARE,
                Utils.TappablesManager.Tappable.RarityE.EPIC => Rarity.EPIC,
                Utils.TappablesManager.Tappable.RarityE.LEGENDARY => Rarity.LEGENDARY,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(Utils.TappablesManager.Tappable)),
            };

        public static Rarity FromEncounter(Utils.TappablesManager.Encounter.RarityE rarity)
            => rarity switch
            {
                Utils.TappablesManager.Encounter.RarityE.COMMON => Rarity.COMMON,
                Utils.TappablesManager.Encounter.RarityE.UNCOMMON => Rarity.UNCOMMON,
                Utils.TappablesManager.Encounter.RarityE.RARE => Rarity.RARE,
                Utils.TappablesManager.Encounter.RarityE.EPIC => Rarity.EPIC,
                Utils.TappablesManager.Encounter.RarityE.LEGENDARY => Rarity.LEGENDARY,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(Utils.TappablesManager.Tappable)),
            };

        public static Rarity FromAdventure(Buildplate.Model.AdventureRarity rarity)
            => rarity switch
            {
                Buildplate.Model.AdventureRarity.COMMON => Rarity.COMMON,
                Buildplate.Model.AdventureRarity.UNCOMMON => Rarity.UNCOMMON,
                Buildplate.Model.AdventureRarity.RARE => Rarity.RARE,
                Buildplate.Model.AdventureRarity.EPIC => Rarity.EPIC,
                Buildplate.Model.AdventureRarity.LEGENDARY => Rarity.LEGENDARY,
                Buildplate.Model.AdventureRarity.OOBE => Rarity.OOBE,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(Buildplate.Model.AdventureRarity)),
            };

        public static Rarity FromDb(RarityEF rarity)
            => rarity switch
            {
                RarityEF.Common => Rarity.COMMON,
                RarityEF.Uncommon => Rarity.UNCOMMON,
                RarityEF.Rare => Rarity.RARE,
                RarityEF.Epic => Rarity.EPIC,
                RarityEF.Legendary => Rarity.LEGENDARY,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(RarityEF)),
            };
    }

    extension(Rarity rarity)
    {
        public RarityEF ToDb()
            => rarity switch
            {
                Rarity.COMMON => RarityEF.Common,
                Rarity.UNCOMMON => RarityEF.Uncommon,
                Rarity.RARE => RarityEF.Rare,
                Rarity.EPIC => RarityEF.Epic,
                Rarity.LEGENDARY => RarityEF.Legendary,
                _ => throw new InvalidEnumArgumentException(nameof(rarity), (int)rarity, typeof(Rarity)),
            };
    }
}
