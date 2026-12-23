using Solace.Buildplate.Model;

namespace Solace.Db.Earth.Models.Player;

public sealed class PlayerActiveAdventureEF : IEntityWithId<Guid>
{
    public Guid Id { get; set; }

    public required Guid ProfileId { get; set; }

    public ProfileEF Profile { get; set; } = null!;

    public required Guid AdventureBuildplateId { get; set; }

    public required Guid CrystalItemId { get; set; }

    public required AdventureRarity Rarity { get; set; }

    public required double Lat { get; set; }

    public required double Lon { get; set; }

    public required string TileId { get; set; }

    public required DateTimeOffset SpawnTime { get; set; }

    public required DateTimeOffset ExpirationTime { get; set; }

    public bool IsDirty { get; set; }

    public bool ChestOpened { get; set; }
}
