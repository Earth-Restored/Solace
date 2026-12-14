namespace Solace.Db.Migrator.Core.Old.Earth;

public interface IEntityWithId<TId>
    where TId : notnull
{
    TId Id { get; set; }
}