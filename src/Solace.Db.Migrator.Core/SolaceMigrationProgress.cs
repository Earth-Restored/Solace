namespace Solace.Db.Migrator.Core;

public sealed record SolaceMigrationProgress(
    SolaceMigrationStage Stage,
    string Message,
    int? CompletedItems = null,
    int? TotalItems = null);
