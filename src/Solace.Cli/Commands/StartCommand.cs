using System.CommandLine;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class StartCommand
{
    public static Command CreateCommand()
    {
        var noWaitOption = new Option<bool>("--no-wait")
        {
            Description = "Return immediately after 'docker compose up -d' without waiting for services",
        };

        var command = new Command("start", "Start the Solace server")
        {
            noWaitOption,
        };

        command.SetAction(async (parseResult, cancellationToken) => await RunAsync(InstallDirectory.Resolve(), parseResult.GetValue(noWaitOption), cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, bool noWait, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        if (!File.Exists(Path.Combine(workingDirectory, ".env")) ||
            !File.Exists(Path.Combine(workingDirectory, "Caddyfile")))
        {
            var setupInstruction = Program.IsInteractiveMenu
                ? "Select [bold green]First-Time Setup[/] first."
                : "Run [bold green]solace setup[/] first.";
            AnsiConsole.MarkupLine($"[bold yellow]Solace is not configured yet.[/] {setupInstruction}");
            return 1;
        }

        var envPath = Path.Combine(workingDirectory, ".env");
        var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);

        var systemdUnit = await SystemdService.GetManagedUnitAsync(workingDirectory, cancellationToken);
        if (systemdUnit is not null)
        {
            AnsiConsole.MarkupLine($"[cyan]Starting Solace via systemd ({Markup.Escape(systemdUnit.ServiceName)}.service)...[/]");
            var systemdExitCode = await SystemdService.StartUnitAsync(systemdUnit, workingDirectory, cancellationToken);
            if (systemdExitCode != 0)
            {
                AnsiConsole.MarkupLine($"[bold red]Failed to start {Markup.Escape(systemdUnit.ServiceName)}.service.[/] Check [grey]{Markup.Escape(SystemdService.GetJournalHint(systemdUnit))}[/].");
                return systemdExitCode;
            }
        }
        else
        {
            // Keep COMPOSE_FILE in .env synced in case the user added docker-compose.override.yaml after setup
            var composeFiles = DockerComposeService.GetComposeFiles(workingDirectory);
            if (composeFiles.Count > 0)
            {
                var expectedComposeFile = string.Join(":", composeFiles);
                if (!string.Equals(env.GetOrDefault("COMPOSE_FILE"), expectedComposeFile, StringComparison.Ordinal))
                {
                    env.Set("COMPOSE_PATH_SEPARATOR", ":");
                    env.Set("COMPOSE_FILE", expectedComposeFile);
                    await env.SaveAsync(envPath, cancellationToken);
                }
            }

            if (await DockerComposeService.AreAnyComposeImagesMissingAsync(workingDirectory, cancellationToken))
            {
                AnsiConsole.MarkupLine("[cyan]Pulling missing container images...[/]");
                var pullCode = await DockerComposeService.PullImagesWithRetryAsync(workingDirectory, cancellationToken);
                if (pullCode is not 0)
                {
                    AnsiConsole.MarkupLine("[bold red]Failed to pull Solace container images.[/]");
                    return pullCode;
                }
            }

            AnsiConsole.MarkupLine("[cyan]Starting Solace containers...[/]");
            var exitCode = await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["up", "-d"], cancellationToken: cancellationToken);
            if (exitCode != 0)
            {
                AnsiConsole.MarkupLine("[bold red]Failed to start Solace containers.[/]");
                return exitCode;
            }
        }

        if (!noWait)
        {
            await WaitForCoreServicesAsync(workingDirectory, cancellationToken);
        }

        var portalUrl = env.GetOrDefault("SHARED_PUBLICENDPOINTS_WEBPORTAL", "http://localhost");
        var locatorUrl = env.GetOrDefault("SHARED_PUBLICENDPOINTS_LOCATOR");
        var authUrl = env.GetOrDefault("SHARED_PUBLICENDPOINTS_AUTHSERVER");

        AnsiConsole.WriteLine();
        var body = $"[bold green]Web Portal:[/]  [link]{Markup.Escape(portalUrl!)}[/]";
        if (!string.IsNullOrWhiteSpace(locatorUrl))
        {
            body += $"\n[bold green]Locator:[/]     {Markup.Escape(locatorUrl)}";
        }

        if (!string.IsNullOrWhiteSpace(authUrl))
        {
            body += $"\n[bold green]Auth Server:[/] {Markup.Escape(authUrl)}";
        }

        AnsiConsole.Write(new Panel(body)
        {
            Header = new PanelHeader("[bold green] Solace is Running [/]"),
            Border = BoxBorder.Rounded,
        });

        return 0;
    }

    private static async Task WaitForCoreServicesAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var deadline = TimeProvider.System.GetUtcNow().AddSeconds(90);

        await ConsoleProgress.CreateTaskProgress()
            .StartAsync(async ctx =>
            {
                var startTask = ctx.AddTask("Waiting for services to start...");
                startTask.IsIndeterminate = true;

                var lastRunning = 0;
                var lastTotal = 0;

                while (TimeProvider.System.GetUtcNow() < deadline && !cancellationToken.IsCancellationRequested)
                {
                    var entries = await DockerComposeService.GetPsAsync(workingDirectory, cancellationToken);
                    var running = entries.Count(e => string.Equals(e.State, "running", StringComparison.OrdinalIgnoreCase));
                    var ready = entries.Count(e =>
                        string.Equals(e.State, "running", StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(e.Health) || string.Equals(e.Health, "healthy", StringComparison.OrdinalIgnoreCase)));
                    var total = entries.Count;
                    lastRunning = running;
                    lastTotal = total;

                    var webPortal = entries.FirstOrDefault(e => string.Equals(e.Service, "web-portal", StringComparison.OrdinalIgnoreCase));
                    var caddy = entries.FirstOrDefault(e => string.Equals(e.Service, "caddy", StringComparison.OrdinalIgnoreCase));

                    var webReady = webPortal is not null &&
                        string.Equals(webPortal.State, "running", StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(webPortal.Health) || string.Equals(webPortal.Health, "healthy", StringComparison.OrdinalIgnoreCase));

                    var caddyReady = caddy is not null &&
                        string.Equals(caddy.State, "running", StringComparison.OrdinalIgnoreCase);

                    if (webReady && caddyReady)
                    {
                        startTask.IsIndeterminate = false;
                        if (total > 0)
                        {
                            startTask.MaxValue = total;
                        }

                        startTask.Value = startTask.MaxValue;
                        startTask.Description = $"[green]Services started[/] ({running}/{total} running)";
                        startTask.StopTask();
                        return;
                    }

                    if (total > 0)
                    {
                        startTask.IsIndeterminate = false;
                        startTask.MaxValue = total;
                        // Keep below MaxValue until core services pass readiness checks so the task isn't prematurely marked finished
                        startTask.Value = Math.Min(ready, total - 1);
                    }

                    startTask.Description = $"Starting services ({running}/{total} running)...";

                    await Task.Delay(1500, cancellationToken);
                }

                startTask.Description = $"[yellow]Timed out waiting for services[/] ({lastRunning}/{lastTotal} running)";
                startTask.StopTask();
            });
    }
}
