using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Text;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

#pragma warning disable MA0048 // Settings and command share a file
internal sealed class MigrateSettings
{
    public string? OldPath { get; init; }
    public bool AutoConfirm { get; init; }
}

internal static class MigrateCommand
{
    private const string TempOverrideFileName = "docker-compose.migrate-temp.yaml";

    public static Command CreateCommand()
    {
        var oldPathOption = new Option<string?>("--old-path", "-p") { Description = "Path to old pre-1.0 Solace installation folder" };
        var yesOption = new Option<bool>("--yes", "-y") { Description = "Skip confirmation prompts" };

        var command = new Command("migrate", "Migrate data from a pre-1.0 Solace installation")
        {
            oldPathOption,
            yesOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var settings = new MigrateSettings
            {
                OldPath = parseResult.GetValue(oldPathOption),
                AutoConfirm = parseResult.GetValue(yesOption),
            };

            return await RunAsync(InstallDirectory.Resolve(), settings, cancellationToken);
        });

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, MigrateSettings settings, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        var migratorExeName = OperatingSystem.IsWindows() ? "solace-migrator.exe" : "solace-migrator";
        var migratorPath = Path.Combine(workingDirectory, "migrator", migratorExeName);
        if (!File.Exists(migratorPath))
        {
            var appDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrEmpty(appDir))
            {
                var candidate = Path.Combine(appDir, "migrator", migratorExeName);
                if (File.Exists(candidate))
                {
                    migratorPath = candidate;
                }
            }
        }

        if (!File.Exists(migratorPath))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Bundled migrator executable not found at [yellow]{Markup.Escape(migratorPath)}[/].");
            return 1;
        }

        var oldPath = settings.OldPath;
        if (string.IsNullOrWhiteSpace(oldPath))
        {
            oldPath = AnsiConsole.Prompt(
                new TextPrompt<string>("[yellow]Enter path to old pre-1.0 installation (folder with components, data, launcher, staticdata):[/]")
                    .Validate(p => Directory.Exists(p.Trim().Trim('"'))
                        ? ValidationResult.Success()
                        : ValidationResult.Error("[red]Directory does not exist.[/]"))).Trim().Trim('"');
        }
        else if (!Directory.Exists(oldPath))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Directory not found: {Markup.Escape(oldPath)}");
            return 1;
        }

        var env = await EnvFile.LoadOrCreateAsync(Path.Combine(workingDirectory, ".env"), cancellationToken);
        var postgresHost = env.GetOrDefault("POSTGRES_HOST", "localhost")!;
        var postgresPort = env.GetOrDefault("POSTGRES_PORT", "5432")!;
        var postgresUser = env.GetOrDefault("POSTGRES_USER", "postgres")!;
        var postgresPassword = env.GetOrDefault("POSTGRES_PASSWORD", "postgres")!;
        var objectStorePort = env.GetOrDefault("OBJECT_STORE_PORT", "8080")!;
        var objectStoreEndpoint = $"http://localhost:{objectStorePort}/";

        var tempOverridePath = Path.Combine(workingDirectory, TempOverrideFileName);
        var tempOverrideContent = string.Create(
            CultureInfo.InvariantCulture,
            $"""
            services:
              postgres:
                ports:
                  - "127.0.0.1:{postgresPort}:5432"
              object-store:
                ports:
                  - "127.0.0.1:{objectStorePort}:{objectStorePort}"
            """);

        try
        {
            var stoppedViaSystemd = false;
            var systemdUnit = await SystemdService.GetManagedUnitAsync(workingDirectory, cancellationToken);
            if (systemdUnit is not null)
            {
                var systemdStatus = await SystemdService.GetUnitStatusAsync(systemdUnit, cancellationToken);
                if (systemdStatus.IsActive)
                {
                    AnsiConsole.MarkupLine($"[cyan]Stopping Solace via systemd ({Markup.Escape(systemdUnit.ServiceName)}.service)...[/]");
                    var stopCode = await SystemdService.StopUnitAsync(systemdUnit, workingDirectory, cancellationToken);
                    if (stopCode is not 0)
                    {
                        AnsiConsole.MarkupLine($"[bold red]Failed to stop {Markup.Escape(systemdUnit.ServiceName)}.service.[/]");
                        return stopCode;
                    }

                    stoppedViaSystemd = true;
                }
            }

            if (!stoppedViaSystemd)
            {
                AnsiConsole.MarkupLine("[cyan]Stopping running Solace containers...[/]");
                await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["down"], cancellationToken: cancellationToken);
            }

            await File.WriteAllTextAsync(tempOverridePath, tempOverrideContent + "\n", new UTF8Encoding(false), cancellationToken);

            AnsiConsole.MarkupLine("[cyan]Starting postgres and object-store for migration...[/]");
            var upCode = await DockerComposeService.RunComposeStreamingAsync(
                workingDirectory,
                ["up", "-d", "postgres", "object-store"],
                extraComposeFile: TempOverrideFileName,
                cancellationToken: cancellationToken);

            if (upCode != 0)
            {
                AnsiConsole.MarkupLine("[bold red]Failed to start postgres and object-store.[/]");
                return upCode;
            }

            var objectStorePortNumber = int.TryParse(objectStorePort, CultureInfo.InvariantCulture, out var parsedPort) ? parsedPort : 8080;
            var servicesReady = await WaitForMigrationServicesAsync(
                workingDirectory,
                postgresUser,
                objectStorePortNumber,
                TempOverrideFileName,
                cancellationToken);

            if (!servicesReady)
            {
                AnsiConsole.MarkupLine("[bold red]Timed out waiting for postgres and object-store to become ready.[/]");
                return 1;
            }

            var migratorArgs = new List<string>
            {
                "--skip-intro",
                "--old-path", oldPath,
                "--host", postgresHost,
                "--port", postgresPort,
                "--user", postgresUser,
                "--password", postgresPassword,
                "--endpoint", objectStoreEndpoint,
            };

            if (settings.AutoConfirm)
            {
                migratorArgs.Add("-y");
            }

            return await DockerComposeService.RunProcessStreamingAsync(migratorPath, migratorArgs, workingDirectory, cancellationToken: cancellationToken);
        }
        finally
        {
            if (File.Exists(tempOverridePath))
            {
                File.Delete(tempOverridePath);
            }

            AnsiConsole.MarkupLine("[cyan]Stopping temporary migration containers...[/]");
            await DockerComposeService.RunComposeCaptureAsync(workingDirectory, ["down"], cancellationToken: CancellationToken.None);
        }
    }

    private static async Task<bool> WaitForMigrationServicesAsync(
        string workingDirectory,
        string postgresUser,
        int objectStorePort,
        string extraComposeFile,
        CancellationToken cancellationToken)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
        var postgresReady = false;
        var objectStoreReady = false;

        await ConsoleProgress.CreateTaskProgress()
            .StartAsync(async ctx =>
            {
                var waitTask = ctx.AddTask("Waiting for migration services (postgres: [yellow]starting[/], object-store: [yellow]starting[/])...", maxValue: 2);

                while (TimeProvider.System.GetUtcNow() < deadline && !cancellationToken.IsCancellationRequested)
                {
                    if (!postgresReady)
                    {
                        var (pgExit, _, _) = await DockerComposeService.RunComposeCaptureAsync(
                            workingDirectory,
                            ["exec", "-T", "postgres", "pg_isready", "-U", postgresUser],
                            extraComposeFile: extraComposeFile,
                            cancellationToken: cancellationToken);
                        postgresReady = pgExit == 0;
                    }

                    if (!objectStoreReady)
                    {
                        objectStoreReady = await CheckObjectStoreHealthAsync(objectStorePort, cancellationToken);
                    }

                    waitTask.Value = (postgresReady ? 1 : 0) + (objectStoreReady ? 1 : 0);

                    if (postgresReady && objectStoreReady)
                    {
                        waitTask.Description = "[green]Migration services ready[/] (postgres, object-store)";
                        waitTask.StopTask();
                        return;
                    }

                    var pgStatus = postgresReady ? "[green]ready[/]" : "[yellow]starting[/]";
                    var objStatus = objectStoreReady ? "[green]ready[/]" : "[yellow]starting[/]";
                    waitTask.Description = $"Waiting for migration services (postgres: {pgStatus}, object-store: {objStatus})...";

                    await Task.Delay(1000, cancellationToken);
                }

                waitTask.StopTask();
            });

        return postgresReady && objectStoreReady;
    }

    private static async Task<bool> CheckObjectStoreHealthAsync(int port, CancellationToken cancellationToken)
    {
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
            using var request = new HttpRequestMessage(HttpMethod.Get, string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/health"))
            {
                Version = HttpVersion.Version20,
                VersionPolicy = HttpVersionPolicy.RequestVersionExact,
            };

            using var response = await client.SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }
}
