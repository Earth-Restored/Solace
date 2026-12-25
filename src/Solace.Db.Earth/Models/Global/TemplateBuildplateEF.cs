using Solace.Db.Earth.Models.Player;

namespace Solace.Db.Earth.Models.Global;

public sealed class TemplateBuildplateEF : IEntityWithId<Guid>
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public TemplateBuildplateTypeEF Type { get; set; } = TemplateBuildplateTypeEF.Other;

    public required int Size { get; set; }

    public required int Offset { get; set; }

    public required int BlocksPerMeter { get; set; }

    public int? RequiredLevel { get; set; }

    public int? Order { get; set; }

    public required bool Night { get; set; }

    public required Guid ServerDataObjectId { get; set; }

    public required Guid PreviewObjectId { get; set; }

    public IList<PlayerBuildplateEF> PlayerBuildplates { get; set; } = [];
}