using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Solace.Db.Earth;
using Solace.Db.Playfab;
using Solace.ObjectStore.Client;
using Solace.WebPortal.Common.Features.Data;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Data;

public sealed partial class DataArchiveService(
    EarthDbContext earthDb,
    PlayfabDbContext playfabDb,
    ApplicationDbContext webPortalDb,
    ObjectStoreClient objectStore,
    TimeProvider timeProvider,
    IConfiguration configuration,
    ILogger<DataArchiveService> logger)
{
    private const string FormatVersion = "1";
    private const long DefaultMaxExtractedBytes = 4L * 1024 * 1024 * 1024;
    private const int DefaultMaxEntryCount = 100_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static readonly HashSet<string> ExcludedTables = [with(StringComparer.OrdinalIgnoreCase), "DataProtectionKeys"];
    private static readonly HashSet<string> AllowedPgRestoreEntryTypes =
    [
        with(StringComparer.OrdinalIgnoreCase),
        "ENCODING",
        "STDSTRINGS",
        "SEARCHPATH",
        "DATABASE",
        "SCHEMA",
        "TABLE",
        "TABLE DATA",
        "SEQUENCE",
        "SEQUENCE OWNED BY",
        "SEQUENCE SET",
        "DEFAULT",
        "CONSTRAINT",
        "FK CONSTRAINT",
        "INDEX",
        "COMMENT",
        "TYPE",
    ];

    public async Task<Stream> ExportAsync(CancellationToken cancellationToken)
    {
        var temporaryDirectory = Directory.CreateTempSubdirectory("solace-export-");
        try
        {
            var databases = new Dictionary<string, (DbContext Context, string Name)>(StringComparer.Ordinal)
            {
                ["Earth"] = (earthDb, await GetDatabaseName(earthDb)),
                ["Playfab"] = (playfabDb, await GetDatabaseName(playfabDb)),
                ["WebPortal"] = (webPortalDb, await GetDatabaseName(webPortalDb)),
            };

            var objectIds = new List<Guid>();
            await foreach (var objectId in objectStore.ListIdsAsync(cancellationToken))
            {
                objectIds.Add(objectId);
            }

            foreach (var (key, database) in databases)
            {
                var dumpArguments = new List<string>
                {
                    "--format=custom",
                    "--no-owner",
                    "--no-privileges",
                    "--file",
                    Path.Combine(temporaryDirectory.FullName, $"{key.ToLowerInvariant()}.dump"),
                };
                if (string.Equals(key, "Earth", StringComparison.Ordinal))
                {
                    dumpArguments.Add("--exclude-table-data=public.\"DataProtectionKeys\"");
                }

                await RunPostgresToolAsync("pg_dump", database.Context.Database.GetConnectionString()!, dumpArguments, cancellationToken);
            }

            var manifest = new DataArchiveManifest(
                FormatVersion,
                Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0.0",
                timeProvider.GetUtcNow(),
                [.. objectIds.Select(id => id.ToString("D"))],
                databases.ToDictionary(pair => pair.Key, pair => pair.Value.Name, StringComparer.Ordinal));

            var exportFilePath = Path.Combine(Path.GetTempPath(), $"solace-export-{Guid.NewGuid():N}.zip");
            var archive = new FileStream(exportFilePath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, bufferSize: 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            try
            {
                using (var zip = new ZipArchive(archive, ZipArchiveMode.Create, leaveOpen: true))
                {
                    var manifestEntry = zip.CreateEntry("manifest.json", CompressionLevel.Fastest);
                    await using (var manifestStream = manifestEntry.Open())
                    {
                        await JsonSerializer.SerializeAsync(manifestStream, manifest, JsonOptions, cancellationToken);
                    }

                    foreach (var key in databases.Keys)
                    {
                        var entry = zip.CreateEntry($"{key.ToLowerInvariant()}.dump", CompressionLevel.Fastest);
                        await using var destination = entry.Open();
                        await using var source = File.OpenRead(Path.Combine(temporaryDirectory.FullName, $"{key.ToLowerInvariant()}.dump"));
                        await source.CopyToAsync(destination, cancellationToken);
                    }

                    foreach (var objectId in objectIds)
                    {
                        await using var source = await objectStore.GetStreamAsync(objectId, cancellationToken)
                            ?? throw new InvalidOperationException($"Object store object '{objectId}' disappeared during export.");
                        var entry = zip.CreateEntry($"objects/{objectId:D}", CompressionLevel.Fastest);
                        await using var destination = entry.Open();
                        await source.CopyToAsync(destination, cancellationToken);
                    }
                }

                archive.Position = 0;
                return archive;
            }
            catch
            {
                await archive.DisposeAsync();
                throw;
            }
        }
        finally
        {
            temporaryDirectory.Delete(recursive: true);
        }
    }

    public async Task ImportAsync(Stream archiveStream, DataConflictResolution conflictResolution, CancellationToken cancellationToken)
    {
        var temporaryDirectory = Directory.CreateTempSubdirectory($"solace-import-{Guid.NewGuid()}");
        var stagingDatabases = new List<string>();

        try
        {
            var archivePath = Path.Combine(temporaryDirectory.FullName, "archive.zip");
            await using (var archiveFile = File.Create(archivePath))
            {
                await archiveStream.CopyToAsync(archiveFile, cancellationToken);
            }

            await ExtractArchiveSafelyAsync(archivePath, temporaryDirectory.FullName, DefaultMaxExtractedBytes, DefaultMaxEntryCount, cancellationToken);
            var manifest = await ReadManifestAsync(Path.Combine(temporaryDirectory.FullName, "manifest.json"), cancellationToken);
            ValidateManifest(manifest, temporaryDirectory.FullName);

            var contexts = new (string Key, DbContext Live, Func<string, DbContext> CreateStaging)[]
            {
                ("Earth", earthDb, EarthDbContext.CreateFromConnection),
                ("Playfab", playfabDb, PlayfabDbContext.CreateFromConnection),
                ("WebPortal", webPortalDb, connectionString => ApplicationDbContext.CreateFromConnection(connectionString, true)),
            };

            foreach (var (key, live, createStaging) in contexts)
            {
                var dumpPath = Path.Combine(temporaryDirectory.FullName, $"{key.ToLowerInvariant()}.dump");
                var tocOutput = await RunPostgresToolAndCaptureAsync("pg_restore", ["--list", dumpPath], cancellationToken);
                ValidatePgRestoreToc(tocOutput);

                var stagingName = $"solace_import_{Guid.NewGuid():N}";
                stagingDatabases.Add(stagingName);
                var stagingConnection = await CreateStagingDatabaseAsync(live.Database.GetDbConnection().ConnectionString, stagingName, cancellationToken);
                await RunPostgresToolAsync("pg_restore", stagingConnection, ["--exit-on-error", "--no-owner", "--no-privileges", dumpPath], cancellationToken);

                await using var staging = createStaging(stagingConnection);
                await staging.Database.MigrateAsync(cancellationToken);
                await MergeDatabaseAsync(staging, live, conflictResolution, cancellationToken);
            }

            await RestoreObjectsAsync(temporaryDirectory.FullName, manifest, conflictResolution, cancellationToken);
        }
        finally
        {
            foreach (var stagingDatabase in stagingDatabases)
            {
                try
                {
                    await DropDatabaseAsync(earthDb.Database.GetDbConnection().ConnectionString, stagingDatabase, CancellationToken.None);
                }
                catch (Exception exception)
                {
                    LogFailedToDropDatabase(exception, stagingDatabase);
                }
            }

            temporaryDirectory.Delete(recursive: true);
        }
    }

    private static async Task<string> GetDatabaseName(DbContext context)
        => context.Database.GetDbConnection().Database;

    private static async Task<DataArchiveManifest> ReadManifestAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = File.OpenRead(path);

        return await JsonSerializer.DeserializeAsync<DataArchiveManifest>(stream, JsonOptions, cancellationToken)
            ?? throw new InvalidDataException("The archive manifest is empty.");
    }

    private static void ValidateManifest(DataArchiveManifest manifest, string directory)
    {
        if (manifest.FormatVersion != FormatVersion)
        {
            throw new InvalidDataException($"Unsupported archive format version '{manifest.FormatVersion}'.");
        }

        foreach (var name in (ReadOnlySpan<string>)["earth.dump", "playfab.dump", "webportal.dump",])
        {
            if (!File.Exists(Path.Combine(directory, name)))
            {
                throw new InvalidDataException($"The archive is missing '{name}'.");
            }
        }
    }

    private static async Task<string> CreateStagingDatabaseAsync(string connectionString, string database, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" };

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand($"""
            CREATE DATABASE {QuoteIdentifier(database)}
            """, connection);
        await command.ExecuteNonQueryAsync(cancellationToken);

        builder.Database = database;

        return builder.ConnectionString;
    }

    private static async Task DropDatabaseAsync(string connectionString, string database, CancellationToken cancellationToken)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" };

        await using var connection = new NpgsqlConnection(builder.ConnectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand($"""
            DROP DATABASE IF EXISTS {QuoteIdentifier(database)} WITH (FORCE)
            """, connection);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task MergeDatabaseAsync(DbContext source, DbContext destination, DataConflictResolution resolution, CancellationToken cancellationToken)
    {
        await using var sourceConnection = (NpgsqlConnection)source.Database.GetDbConnection();
        await using var destinationConnection = (NpgsqlConnection)destination.Database.GetDbConnection();
        await sourceConnection.OpenAsync(cancellationToken);
        await destinationConnection.OpenAsync(cancellationToken);
        await using var transaction = await destinationConnection.BeginTransactionAsync(cancellationToken);

        var tables = await GetTablesAsync(sourceConnection, cancellationToken);
        foreach (var table in tables)
        {
            if (ExcludedTables.Contains(table))
            {
                continue;
            }

            var columns = await GetColumnsAsync(sourceConnection, table, cancellationToken);
            if (columns.Count is 0)
            {
                continue;
            }

            var primaryKeys = await GetPrimaryKeyColumnsAsync(sourceConnection, table, cancellationToken);

            var insertSql = $"""
                INSERT INTO {QuoteIdentifier(table)} ({string.Join(", ", columns.Select(QuoteIdentifier))}) VALUES ({string.Join(", ", columns.Select((_, index) => $"@p{index}"))})
                """;

            if (resolution is DataConflictResolution.Ignore)
            {
                insertSql += " ON CONFLICT DO NOTHING";
            }
            else if (primaryKeys.Count > 0)
            {
                var conflictTarget = string.Join(", ", primaryKeys.Select(QuoteIdentifier));
                var updateSet = string.Join(", ", columns.Select(column => $"{QuoteIdentifier(column)} = EXCLUDED.{QuoteIdentifier(column)}"));
                insertSql += $" ON CONFLICT ({conflictTarget}) DO UPDATE SET {updateSet}";
            }

            await using var select = new NpgsqlCommand($"SELECT {string.Join(", ", columns.Select(QuoteIdentifier))} FROM {QuoteIdentifier(table)}", sourceConnection);
            await using var reader = await select.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                await using var insert = new NpgsqlCommand(insertSql, destinationConnection, transaction);
                for (var index = 0; index < columns.Count; index++)
                {
                    var parameter = insert.Parameters.AddWithValue($"p{index}", reader.GetValue(index));
                    parameter.DataTypeName = reader.GetDataTypeName(index);
                }

                await insert.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static async Task<List<string>> GetTablesAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT table_name FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY table_name
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var tables = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static async Task<List<string>> GetColumnsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("""
            SELECT column_name FROM information_schema.columns WHERE table_schema = 'public' AND table_name = $1 AND is_generated = 'NEVER' AND (identity_generation IS NULL OR identity_generation = 'BY DEFAULT') ORDER BY ordinal_position
            """, connection);
        command.Parameters.AddWithValue(table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var columns = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private async Task RestoreObjectsAsync(string directory, DataArchiveManifest manifest, DataConflictResolution resolution, CancellationToken cancellationToken)
    {
        foreach (var objectIdText in manifest.ObjectIds)
        {
            if (!Guid.TryParse(objectIdText, out var objectId))
            {
                throw new InvalidDataException($"Invalid object ID '{objectIdText}'.");
            }

            var path = Path.Combine(directory, "objects", objectId.ToString("D"));
            if (!File.Exists(path))
            {
                throw new InvalidDataException($"The archive is missing object '{objectId}'.");
            }

            if (resolution is DataConflictResolution.Ignore && await objectStore.ExistsAsync(objectId, cancellationToken))
            {
                continue;
            }

            await using var stream = File.OpenRead(path);
            await objectStore.UpdateAsync(objectId, stream, cancellationToken);
        }
    }

    private async Task RunPostgresToolAsync(string tool, string databaseConnectionString, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var toolPath = tool switch
        {
            "pg_dump" => configuration["Postgres:PgDumpPath"],
            "pg_restore" => configuration["Postgres:PgRestorePath"],
            _ => null,
        };

        var executable = string.IsNullOrWhiteSpace(toolPath) ? tool : toolPath;
        var connectionString = new NpgsqlConnectionStringBuilder(databaseConnectionString);
        var startInfo = new ProcessStartInfo(executable,
        [
            "--host", connectionString.Host ?? "localhost",
            "--port", connectionString.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--username", connectionString.Username ?? "postgres",
            "--dbname", connectionString.Database!,
            .. arguments,
        ])
        {
            FileName = executable,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        startInfo.Environment["PGPASSWORD"] = connectionString.Password;

        var libraryPath = configuration["Postgres:LibraryPath"];
        if (!string.IsNullOrWhiteSpace(libraryPath))
        {
            startInfo.Environment["LD_LIBRARY_PATH"] = libraryPath;
        }

        var preload = configuration["Postgres:LdPreload"];
        if (!string.IsNullOrWhiteSpace(preload))
        {
            startInfo.Environment["LD_PRELOAD"] = preload;
        }

        var output = await Process.RunAndCaptureTextAsync(startInfo, cancellationToken);
        if (output.ExitStatus.ExitCode is not 0)
        {
            throw new InvalidOperationException($"{tool} failed for database '{connectionString.Database}': {output.StandardError}");
        }
    }

    private static async Task<List<string>> GetPrimaryKeyColumnsAsync(NpgsqlConnection connection, string table, CancellationToken cancellationToken)
    {
        const string sql = """
        SELECT kcu.column_name
        FROM information_schema.table_constraints tc
        JOIN information_schema.key_column_usage kcu
            ON tc.constraint_name = kcu.constraint_name
            AND tc.table_schema = kcu.table_schema
        WHERE tc.constraint_type = 'PRIMARY KEY'
          AND tc.table_schema = 'public'
          AND tc.table_name = $1
        ORDER BY kcu.ordinal_position
        """;

        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue(table);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        var primaryKeys = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            primaryKeys.Add(reader.GetString(0));
        }

        return primaryKeys;
    }

    internal static async Task ExtractArchiveSafelyAsync(string archivePath, string destinationDirectory, long maxTotalBytes, int maxEntryCount, CancellationToken cancellationToken)
    {
        var fullDestination = Path.GetFullPath(destinationDirectory);
        var fullDestinationWithSep = fullDestination.EndsWith(Path.DirectorySeparatorChar)
            ? fullDestination
            : fullDestination + Path.DirectorySeparatorChar;

        long totalBytes = 0;
        var entryCount = 0;
        var buffer = new byte[81920];

        using var zip = ZipFile.OpenRead(archivePath);
        foreach (var entry in zip.Entries)
        {
            entryCount++;
            if (entryCount > maxEntryCount)
            {
                throw new InvalidDataException("Archive exceeds the maximum allowed entry count.");
            }

            if (string.IsNullOrEmpty(entry.Name))
            {
                continue;
            }

            var normalizedName = entry.FullName.Replace('\\', '/');
            if (!IsAllowedArchiveEntryPath(normalizedName))
            {
                throw new InvalidDataException($"Archive contains an unexpected entry '{entry.FullName}'.");
            }

            var targetPath = Path.GetFullPath(Path.Combine(fullDestination, normalizedName));
            if (!targetPath.StartsWith(fullDestinationWithSep, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Archive entry '{entry.FullName}' resolves outside the target directory.");
            }

            var parentDirectory = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }

            await using var entryStream = entry.Open();
            await using var outputStream = File.Create(targetPath);
            int bytesRead;
            while ((bytesRead = await entryStream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                totalBytes += bytesRead;
                if (totalBytes > maxTotalBytes)
                {
                    throw new InvalidDataException("Archive exceeds the maximum allowed uncompressed size.");
                }

                await outputStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
            }
        }
    }

    internal static bool IsAllowedArchiveEntryPath(string normalizedPath)
    {
        if (normalizedPath is "manifest.json" or "earth.dump" or "playfab.dump" or "webportal.dump")
        {
            return true;
        }

        if (normalizedPath.StartsWith("objects/", StringComparison.Ordinal))
        {
            var objectIdPart = normalizedPath["objects/".Length..];
            return !objectIdPart.Contains('/') && Guid.TryParse(objectIdPart, out _);
        }

        return false;
    }

    internal static void ValidatePgRestoreToc(string tocOutput)
    {
        foreach (var rawLine in tocOutput.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length is 0 || line.StartsWith(';'))
            {
                continue;
            }

            // Format: "<archiveId>; <classOid> <objOid> <ENTRY TYPE> <schema> <name> ..."
            var semicolonIndex = line.IndexOf(';');
            if (semicolonIndex < 0)
            {
                continue;
            }

            var rest = line[(semicolonIndex + 1)..].TrimStart();
            var parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3)
            {
                continue;
            }

            var matched = false;
            var candidateThree = parts.Length >= 5 ? $"{parts[2]} {parts[3]} {parts[4]}" : null;
            var candidateTwo = parts.Length >= 4 ? $"{parts[2]} {parts[3]}" : null;
            var candidateOne = parts[2];

            if ((candidateThree is not null && AllowedPgRestoreEntryTypes.Contains(candidateThree))
                || (candidateTwo is not null && AllowedPgRestoreEntryTypes.Contains(candidateTwo))
                || AllowedPgRestoreEntryTypes.Contains(candidateOne))
            {
                matched = true;
            }

            if (!matched)
            {
                throw new InvalidDataException($"Database dump contains disallowed pg_restore object type: '{line}'.");
            }
        }
    }

    private async Task<string> RunPostgresToolAndCaptureAsync(string tool, IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        var toolPath = tool switch
        {
            "pg_dump" => configuration["Postgres:PgDumpPath"],
            "pg_restore" => configuration["Postgres:PgRestorePath"],
            _ => null,
        };

        var executable = string.IsNullOrWhiteSpace(toolPath) ? tool : toolPath;
        var startInfo = new ProcessStartInfo(executable, arguments)
        {
            FileName = executable,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        var libraryPath = configuration["Postgres:LibraryPath"];
        if (!string.IsNullOrWhiteSpace(libraryPath))
        {
            startInfo.Environment["LD_LIBRARY_PATH"] = libraryPath;
        }

        var preload = configuration["Postgres:LdPreload"];
        if (!string.IsNullOrWhiteSpace(preload))
        {
            startInfo.Environment["LD_PRELOAD"] = preload;
        }

        var output = await Process.RunAndCaptureTextAsync(startInfo, cancellationToken);
        if (output.ExitStatus.ExitCode is not 0)
        {
            throw new InvalidDataException($"{tool} failed: {output.StandardError}");
        }

        return output.StandardOutput;
    }

    private static string QuoteIdentifier(string identifier)
        => $"\"{identifier.Replace("\"", "\"\"")}\"";

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to drop staging database {DatabaseName}")]
    private partial void LogFailedToDropDatabase(Exception exception, string DatabaseName);
}
