using Solace.Buildplate.Model;

#pragma warning disable CA1716
namespace Solace.Db.Earth.Models.Global;
#pragma warning restore CA1716

public sealed class EncounterBuildplateEF : IEntityWithId<Guid>
{
    public Guid Id { get; set; }

    public string Name { get; set; } = "";

    public AdventureRarity Rarity { get; set; } = AdventureRarity.COMMON;

    public AdventureEncounterType EncounterType { get; set; } = AdventureEncounterType.SHORT_8X8_HOSTILE;

    public string MapIcon { get; set; } = "genoa:adventure_generic_map";

    public required int Size { get; set; }

    public required int Offset { get; set; }

    public required int BlocksPerMeter { get; set; }

    public bool Night { get; set; }

    public int Weight { get; set; } = 10;

    public AdventureRarity ChestRarity { get; set; } = AdventureRarity.COMMON;

    public string? AdventureLogicJson { get; set; }

    public required Guid ServerDataObjectId { get; set; }

    public Guid? PreviewObjectId { get; set; }
}
