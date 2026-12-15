using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Solace.Mobile.Android.Services;

public sealed class PostgresProcessManager : IAsyncDisposable
{
    private const int SigInt = 2;
    private const int SigTerm = 15;

    private readonly string _nativeLibDir;
    private readonly string _filesDir;
    private readonly string _cacheDir;
    private readonly string _password;
    private readonly int _port;
    private readonly Action<string> _log;

    private Process? _process;

    public PostgresProcessManager(
        string nativeLibDir,
        string filesDir,
        string cacheDir,
        string password,
        int port,
        Action<string> log)
    {
        _nativeLibDir = nativeLibDir;
        _filesDir = filesDir;
        _cacheDir = cacheDir;
        _password = password;
        _port = port;
        _log = log;
    }

    public string PgDataDir => Path.Combine(_filesDir, "pgdata");
    public string PgShareDir => Path.Combine(_filesDir, "postgres", "share");
    public string PgLibDir => Path.Combine(_filesDir, "postgres", "lib");
    public string PgRunDir => Path.Combine(_cacheDir, "pg_run");
    public string PgTmpDir => Path.Combine(_cacheDir, "tmp");
    public string PgDumpPath => Path.Combine(_nativeLibDir, "libpg_dump.so");
    public string PgRestorePath => Path.Combine(_nativeLibDir, "libpg_restore.so");
    public string LdPreloadPath => Path.Combine(_nativeLibDir, "libandroid-shmem.so");

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(PgRunDir);
        Directory.CreateDirectory(PgTmpDir);

        var postgresExe = Path.Combine(_nativeLibDir, "libpostgres.so");
        var initdbExe = Path.Combine(_nativeLibDir, "libinitdb.so");
        var isReadyExe = Path.Combine(_nativeLibDir, "libpg_isready.so");

        if (!File.Exists(postgresExe))
        {
            throw new FileNotFoundException($"Bundled PostgreSQL binary not found at '{postgresExe}'. Run scripts/build-android-deps.ps1 first.");
        }

        if (!File.Exists(Path.Combine(PgDataDir, "global", "pg_control")))
        {
            await InitializeClusterAsync(initdbExe, cancellationToken);
        }

        EnsureMobileConfig();
        CleanupStalePidFile();

        _log($"Starting PostgreSQL 18 on 127.0.0.1:{_port}...");

        var startInfo = CreateProcessStartInfo(postgresExe);
        startInfo.ArgumentList.Add("-D");
        startInfo.ArgumentList.Add(PgDataDir);
        startInfo.ArgumentList.Add("-k");
        startInfo.ArgumentList.Add(PgRunDir);
        startInfo.ArgumentList.Add("-p");
        startInfo.ArgumentList.Add(_port.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("listen_addresses=127.0.0.1");

        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                _log($"[pg] {e.Data}");
            }
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data))
            {
                _log($"[pg] {e.Data}");
            }
        };

        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start libpostgres.so process.");
        }

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        _process = process;

        await WaitForReadyAsync(isReadyExe, process, cancellationToken);
        _log($"PostgreSQL is ready on 127.0.0.1:{_port} (PID {process.Id}).");
    }

    public async Task StopAsync()
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process is null)
        {
            return;
        }

        try
        {
            if (!process.HasExited)
            {
                _log($"Stopping PostgreSQL (PID {process.Id})...");
                // SIGINT triggers PostgreSQL Fast Shutdown
                _ = kill(process.Id, SigInt);

                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await process.WaitForExitAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                    _log("PostgreSQL did not exit after SIGINT; sending SIGTERM...");
                    _ = kill(process.Id, SigTerm);
                    using var cts2 = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try
                    {
                        await process.WaitForExitAsync(cts2.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        _log("Force-killing PostgreSQL...");
                        process.Kill(entireProcessTree: true);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            _log($"Warning while stopping PostgreSQL: {exception.Message}");
        }
        finally
        {
            process.Dispose();
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task InitializeClusterAsync(string initdbExe, CancellationToken cancellationToken)
    {
        if (Directory.Exists(PgDataDir))
        {
            Directory.Delete(PgDataDir, recursive: true);
        }

        Directory.CreateDirectory(PgDataDir);
        var pwFile = Path.Combine(PgTmpDir, $"pgpw-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(pwFile, _password, cancellationToken);

        try
        {
            _log("Initializing PostgreSQL 18 database cluster (first launch)...");
            var startInfo = CreateProcessStartInfo(initdbExe);
            startInfo.ArgumentList.Add("-D");
            startInfo.ArgumentList.Add(PgDataDir);
            startInfo.ArgumentList.Add("-U");
            startInfo.ArgumentList.Add("postgres");
            startInfo.ArgumentList.Add($"--pwfile={pwFile}");
            startInfo.ArgumentList.Add("--auth=scram-sha-256");
            startInfo.ArgumentList.Add("--no-locale");
            startInfo.ArgumentList.Add("-E");
            startInfo.ArgumentList.Add("UTF8");
            startInfo.ArgumentList.Add("-L");
            startInfo.ArgumentList.Add(PgShareDir);
            // Tell initdb where libpostgres.so is located
            startInfo.Environment["PG_BACKEND_EXE"] = Path.Combine(_nativeLibDir, "libpostgres.so");

            using var proc = new Process { StartInfo = startInfo };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    _log($"[initdb] {e.Data}");
                }
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    _log($"[initdb] {e.Data}");
                }
            };

            if (!proc.Start())
            {
                throw new InvalidOperationException("Failed to start libinitdb.so.");
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            await proc.WaitForExitAsync(cancellationToken);

            if (proc.ExitCode != 0)
            {
                throw new InvalidOperationException($"libinitdb.so failed with exit code {proc.ExitCode}.");
            }
        }
        finally
        {
            try
            {
                File.Delete(pwFile);
            }
            catch
            {
            }
        }
    }

    private void EnsureMobileConfig()
    {
        var autoConfPath = Path.Combine(PgDataDir, "postgresql.auto.conf");
        var libPath = Directory.Exists(PgLibDir) ? $"{PgLibDir}:$libdir" : "$libdir";
        var config = $"""
            # Managed by Solace Server
            listen_addresses = '127.0.0.1'
            port = {_port}
            unix_socket_directories = '{PgRunDir.Replace("'", "''")}'
            shared_memory_type = 'mmap'
            dynamic_shared_memory_type = 'mmap'
            max_connections = 50
            shared_buffers = '32MB'
            work_mem = '2MB'
            maintenance_work_mem = '16MB'
            max_wal_size = '128MB'
            dynamic_library_path = '{libPath.Replace("'", "''")}'
            """;
        File.WriteAllText(autoConfPath, config + Environment.NewLine);
    }

    private void CleanupStalePidFile()
    {
        var pidFile = Path.Combine(PgDataDir, "postmaster.pid");
        if (!File.Exists(pidFile))
        {
            return;
        }

        try
        {
            var firstLine = File.ReadLines(pidFile).FirstOrDefault();
            if (int.TryParse(firstLine?.Trim(), CultureInfo.InvariantCulture, out var pid) && pid > 0)
            {
                // kill(pid, 0) returns 0 if process exists
                if (kill(pid, 0) is 0)
                {
                    return;
                }
            }

            _log("Removing stale postmaster.pid from previous unclean shutdown.");
            File.Delete(pidFile);
        }
        catch
        {
            // Ignore; postgres will report if still locked
        }
    }

    private async Task WaitForReadyAsync(string isReadyExe, Process pgProcess, CancellationToken cancellationToken)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (pgProcess.HasExited)
            {
                throw new InvalidOperationException($"PostgreSQL exited prematurely with code {pgProcess.ExitCode}.");
            }

            if (File.Exists(isReadyExe))
            {
                var startInfo = CreateProcessStartInfo(isReadyExe);
                startInfo.ArgumentList.Add("-h");
                startInfo.ArgumentList.Add("127.0.0.1");
                startInfo.ArgumentList.Add("-p");
                startInfo.ArgumentList.Add(_port.ToString(CultureInfo.InvariantCulture));
                startInfo.ArgumentList.Add("-U");
                startInfo.ArgumentList.Add("postgres");
                startInfo.ArgumentList.Add("-q");

                using var check = Process.Start(startInfo);
                if (check is not null)
                {
                    await check.WaitForExitAsync(cancellationToken);
                    if (check.ExitCode is 0)
                    {
                        return;
                    }
                }
            }

            await Task.Delay(250, cancellationToken);
        }

        throw new TimeoutException("Timed out waiting for PostgreSQL to accept connections.");
    }

    private ProcessStartInfo CreateProcessStartInfo(string executablePath)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = _filesDir,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        var existingLdPath = Environment.GetEnvironmentVariable("LD_LIBRARY_PATH");
        startInfo.Environment["LD_LIBRARY_PATH"] = string.IsNullOrEmpty(existingLdPath)
            ? _nativeLibDir
            : $"{_nativeLibDir}:{existingLdPath}";

        if (File.Exists(LdPreloadPath))
        {
            startInfo.Environment["LD_PRELOAD"] = LdPreloadPath;
        }

        startInfo.Environment["PGSHARE"] = PgShareDir;
        startInfo.Environment["PGLIB"] = PgLibDir;
        startInfo.Environment["TZ"] = "UTC";
        startInfo.Environment["TMPDIR"] = PgTmpDir;
        startInfo.Environment["HOME"] = _filesDir;
        startInfo.Environment["USER"] = "postgres";
        startInfo.Environment["LOGNAME"] = "postgres";

        return startInfo;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int pid, int sig);
}
