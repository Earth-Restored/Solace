namespace Solace.Db.Migrator.Core.Old.Earth;

public interface IVersionedEntity
{
    int Version { get; set; }
}