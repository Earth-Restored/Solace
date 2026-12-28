using System.Text.Json.Serialization;
using Solace.Db.Earth.Models.Common;
using Solace.Db.Earth.Models.Global;
using Solace.Db.Earth.Models.Player;
using Solace.Db.Earth.Models.Player.Workshop;

namespace Solace.Db.Earth;

[JsonSourceGenerationOptions]
[JsonSerializable(typeof(BoostsEF.ActiveBoost?[]))]
[JsonSerializable(typeof(BoostsEF.ActiveMiniFig?[]))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, BoostsEF.MiniFigRecord>>))]
[JsonSerializable(typeof(CraftingSlotEF[]))]
[JsonSerializable(typeof(Dictionary<Guid, int>))]
[JsonSerializable(typeof(HotbarEF.Item?[]))]
[JsonSerializable(typeof(Rewards))]
[JsonSerializable(typeof(List<Guid>))]
[JsonSerializable(typeof(Guid[]))]
[JsonSerializable(typeof(SharedBuildplateEF.HotbarItem?[]))]
[JsonSerializable(typeof(SmeltingSlotEF[]))]
[JsonSerializable(typeof(TutorialTokenProperties))]
internal sealed partial class DbJsonContext : JsonSerializerContext
{
}