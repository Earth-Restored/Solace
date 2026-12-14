using System.Globalization;

namespace Solace.Db.Migrator.Core;

public sealed class SolaceMigrationOptions
{
    public required string OldPath { get; init; }

    public string PostgresHost { get; init; } = "localhost";

    public int PostgresPort { get; init; } = 5432;

    public string PostgresUsername { get; init; } = "postgres";

    public required string PostgresPassword { get; init; }

    public string EarthDbName { get; init; } = "EarthDb";

    public string WebPortalDbName { get; init; } = "WebPortalDb";

    public required string ObjectStoreEndpoint { get; init; }

    public string BuildConnectionString(string databaseName)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"Host={PostgresHost};Port={PostgresPort};Username={PostgresUsername};Password={PostgresPassword};Database={databaseName}");
}
