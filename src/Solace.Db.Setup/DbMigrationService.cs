using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.WebPortal.Data;

namespace Solace.Db.Setup;

internal sealed partial class DbMigrationService(IServiceProvider serviceProvider, ILogger<DbMigrationService> logger)
{
    public async Task MigrateAllAsync(CancellationToken cancellationToken = default)
    {
        await MigrateAsync<EarthDbContext>("EarthDb", cancellationToken);
        await MigrateAsync<PlayfabDbContext>("PlayfabDb", cancellationToken);
        await MigrateAsync<ApplicationDbContext>("WebPortalDb", cancellationToken);
    }

    private async Task MigrateAsync<TContext>(string databaseName, CancellationToken cancellationToken)
        where TContext : DbContext
    {
        LogMigratingDatabase(logger, databaseName);

        await using var scope = serviceProvider.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<TContext>();
        await context.Database.MigrateAsyncWithLock(cancellationToken);

        LogMigratedDatabase(logger, databaseName);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Migrating {DatabaseName}...")]
    private static partial void LogMigratingDatabase(ILogger logger, string databaseName);

    [LoggerMessage(Level = LogLevel.Information, Message = "Migrated {DatabaseName} successfully.")]
    private static partial void LogMigratedDatabase(ILogger logger, string databaseName);
}
