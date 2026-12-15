namespace Solace.Db.Migrator.Core;

public enum SolaceMigrationStage
{
    ExtractingArchive,
    Connecting,
    MigratingWebDatabase,
    MigratingEarthDatabase,
    MigratingObjectStore,
    Committing,
    Completed,
}
