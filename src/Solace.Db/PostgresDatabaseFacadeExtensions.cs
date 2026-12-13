using System.Data;
using System.Net.Sockets;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Solace.Db;

public static class PostgresDatabaseFacadeExtensions
{
    private const long MigrationLockKey = 8127391104;
    private const int MaxConnectRetries = 20;

    extension(DatabaseFacade database)
    {
        public async Task MigrateAsyncWithLock(CancellationToken cancellationToken = default)
        {
            if (!database.IsNpgsql())
            {
                throw new InvalidOperationException($"MigrateAsyncWithLock can only be used with PostgreSQL. The current provider is '{database.ProviderName}'.");
            }

            var databaseCreator = database.GetService<IRelationalDatabaseCreator>();
            await ExecuteWithConnectRetryAsync(async ct =>
            {
                if (!await databaseCreator.ExistsAsync(ct))
                {
                    try
                    {
                        await databaseCreator.CreateAsync(ct);
                    }
                    catch (PostgresException exception) when (exception.SqlState is "42P04")
                    {
                        // duplicate database, ignore
                    }
                }
            }, cancellationToken);

            var connection = database.GetDbConnection();
            var wasClosed = connection.State is ConnectionState.Closed;

            if (wasClosed)
            {
                await ExecuteWithConnectRetryAsync(
                    ct => connection.OpenAsync(ct),
                    cancellationToken);
            }

            try
            {
                await using (var lockCommand = connection.CreateCommand())
                {
                    lockCommand.CommandText = "SELECT pg_advisory_lock(@lockId);";

                    var param = lockCommand.CreateParameter();
                    param.ParameterName = "lockId";
                    param.Value = MigrationLockKey;
                    lockCommand.Parameters.Add(param);

                    await lockCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                try
                {
                    await database.MigrateAsync(cancellationToken);
                }
                finally
                {
                    await using (var unlockCommand = connection.CreateCommand())
                    {
                        unlockCommand.CommandText = "SELECT pg_advisory_unlock(@lockId);";

                        var param = unlockCommand.CreateParameter();
                        param.ParameterName = "lockId";
                        param.Value = MigrationLockKey;
                        unlockCommand.Parameters.Add(param);

                        await unlockCommand.ExecuteNonQueryAsync(cancellationToken);
                    }
                }
            }
            finally
            {
                if (wasClosed)
                {
                    await connection.CloseAsync();
                }
            }
        }
    }

    private static async Task ExecuteWithConnectRetryAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromMilliseconds(500);
        var maxDelay = TimeSpan.FromSeconds(3);

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action(cancellationToken);
                return;
            }
            catch (Exception exception) when (attempt < MaxConnectRetries && IsTransientConnectException(exception))
            {
                await Task.Delay(delay, cancellationToken);
                delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, maxDelay.Ticks));
            }
        }
    }

    private static bool IsTransientConnectException(Exception exception)
    {
        if (exception is PostgresException pgEx)
        {
            // 57P03: cannot_connect_now (database system is starting up)
            return pgEx.SqlState is "57P03" || pgEx.IsTransient;
        }

        if (exception is NpgsqlException npgsqlEx)
        {
            return npgsqlEx.IsTransient ||
                   npgsqlEx.InnerException is SocketException or IOException or TimeoutException;
        }

        return exception is SocketException or TimeoutException;
    }
}
