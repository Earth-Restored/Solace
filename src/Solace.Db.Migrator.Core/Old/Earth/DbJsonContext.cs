using System.Text.Json.Serialization;
using Solace.Db.Migrator.Core.Old.Earth.Models.Common;
using Solace.Db.Migrator.Core.Old.Earth.Models.Global;
using Solace.Db.Migrator.Core.Old.Earth.Models.Player;
using Solace.Db.Migrator.Core.Old.Earth.Models.Player.Workshop;

namespace Solace.Db.Migrator.Core.Old.Earth;

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(List<ActivityLogEF.Entry>))]
[JsonSerializable(typeof(BoostsEF.ActiveBoost?[]))]
[JsonSerializable(typeof(HotbarEF.Item?[]))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, NonStackableItemInstance>>))]
[JsonSerializable(typeof(Dictionary<string, JournalEF.ItemJournalEntry>))]
[JsonSerializable(typeof(Dictionary<string, TokensEF.Token>))]
[JsonSerializable(typeof(CraftingSlotEF[]))]
[JsonSerializable(typeof(CraftingSlotEF.ActiveJobR), TypeInfoPropertyName = "CraftingActiveJobR")]
[JsonSerializable(typeof(SmeltingSlot[]))]
[JsonSerializable(typeof(SmeltingSlot.ActiveJobR), TypeInfoPropertyName = "SmeltingActiveJobR")]
[JsonSerializable(typeof(NonStackableItemInstance), TypeInfoPropertyName = "OldNonStackableItemInstance")]
[JsonSerializable(typeof(Solace.Db.Earth.Models.Common.NonStackableItemInstance), TypeInfoPropertyName = "EarthNonStackableItemInstance")]
[JsonSerializable(typeof(SharedBuildplateEF.HotbarItem?[]))]
internal sealed partial class DbJsonContext : JsonSerializerContext
{
}
