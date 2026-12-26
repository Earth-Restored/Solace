using System.Diagnostics;
using System.Globalization;
using Npgsql;

namespace Solace.Db.Tests;

public sealed class PostgresTestContainer : IAsyncDisposable
{
    private static readonly SemaphoreSlim InitLock = new(1, 1);
    private static PostgresTestContainer? _shared;

    private readonly string _containerId;

    public static string Host => "127.0.0.1";
    public int Port { get; }
    public static string Username => "postgres";
    public static string Password => "postgres";

    private PostgresTestContainer(string containerId, int port)
    {
        _containerId = containerId;
        Port = port;
    }

    public static async Task<PostgresTestContainer> GetSharedAsync()
    {
        if (_shared is not null)
        {
            return _shared;
        }

        await InitLock.WaitAsync();
        try
        {
            if (_shared is not null)
            {
                return _shared;
            }

            var containerId = await RunDockerAsync("run", "--rm", "-d", "-p", "0:5432", "-e", "POSTGRES_PASSWORD=postgres", "postgres:18-alpine");
            var portOutput = await RunDockerAsync("port", containerId, "5432/tcp");
            // Output format: 0.0.0.0:32768 or [::]:32768
            var firstLine = portOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)[0].Trim();
            var portStr = firstLine[(firstLine.LastIndexOf(':') + 1)..];
            var port = int.Parse(portStr, CultureInfo.InvariantCulture);

            var instance = new PostgresTestContainer(containerId, port);
            await instance.WaitUntilReadyAsync();

            AppDomain.CurrentDomain.ProcessExit += (_, _) =>
            {
                try
                {
                    using var p = Process.Start(new ProcessStartInfo("docker", ["rm", "-f", containerId])
                    {
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                    });
                    p?.WaitForExit(5000);
                }
                catch
                {
                }
            };

            _shared = instance;
            return instance;
        }
        finally
        {
            InitLock.Release();
        }
    }

    public string GetConnectionString(string databaseName)
        => string.Create(CultureInfo.InvariantCulture, $"Host={Host};Port={Port};Username={Username};Password={Password};Database={databaseName}");

    public async Task<string> CreateDatabaseAsync(string prefix = "test")
    {
        var dbName = $"{prefix}_{Guid.NewGuid():N}";
        await using var conn = new NpgsqlConnection(GetConnectionString("postgres"));
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE \"{dbName}\"";
        await cmd.ExecuteNonQueryAsync();
        return dbName;
    }

    private async Task WaitUntilReadyAsync()
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            try
            {
                await using var conn = new NpgsqlConnection(GetConnectionString("postgres"));
                await conn.OpenAsync();
                return;
            }
            catch
            {
                await Task.Delay(250);
            }
        }

        throw new TimeoutException($"PostgreSQL container {_containerId} did not become ready in time.");
    }

    private static async Task<string> RunDockerAsync(params string[] args)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("docker", args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            },
        };
        process.Start();
        var stdout = await process.StandardOutput.ReadToEndAsync();
        var stderr = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"docker {string.Join(' ', args)} failed ({process.ExitCode}): {stderr}");
        }

        return stdout.Trim();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await RunDockerAsync("rm", "-f", _containerId);
        }
        catch
        {
        }
    }
}
