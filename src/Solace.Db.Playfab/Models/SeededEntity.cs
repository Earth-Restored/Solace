namespace Solace.Db.Playfab.Models;

public sealed class SeededEntity
{
    public required string EntityType { get; set; }

    public required string EntityKey { get; set; }

    public required string ContentHash { get; set; }
}
