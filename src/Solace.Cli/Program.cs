using System.CommandLine;
using Solace.Cli.Commands;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli;

internal static class Program
{
    public static bool IsInteractiveMenu { get; private set; }

    private static async Task<int> Main(string[] args)
    {
        UpdateService.CleanupOldWindowsExecutable();

        if (args.Length is 0)
        {
            return await RunInteractiveMenuAsync();
        }

        if (!string.Equals(args[0], "update", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(args[0], "service", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(args[0], "about", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(args[0], SyncStaticDataCommand.CommandName, StringComparison.OrdinalIgnoreCase) &&
            !args.Contains("--help", StringComparer.OrdinalIgnoreCase) &&
            !args.Contains("-h", StringComparer.OrdinalIgnoreCase) &&
            !args.Contains("--version", StringComparer.OrdinalIgnoreCase))
        {
            await ShowUpdateBannerIfUpdateAvailableAsync(InstallDirectory.Resolve());
        }

        var rootCommand = new RootCommand("Solace server management CLI")
        {
            SetupCommand.CreateCommand(),
            StartCommand.CreateCommand(),
            StopCommand.CreateCommand(),
            RestartCommand.CreateCommand(),
            StatusCommand.CreateCommand(),
            UpdateCommand.CreateCommand(),
            ResetPasswordCommand.CreateCommand(),
            LogsCommand.CreateCommand(),
            MigrateCommand.CreateCommand(),
            ServiceCommand.CreateCommand(),
            SyncStaticDataCommand.CreateCommand(),
            AboutCommand.CreateCommand(),
        };

        return await rootCommand.Parse(args).InvokeAsync();
    }

    private static async Task<int> RunInteractiveMenuAsync()
    {
        IsInteractiveMenu = true;
        var workingDirectory = InstallDirectory.Resolve();

        AnsiConsole.Write(new FigletText("Solace").LeftJustified().Color(Color.Green));

        var availableUpdate = await ShowUpdateBannerIfUpdateAvailableAsync(workingDirectory);
        var initialStatusShown = false;

        while (true)
        {
            var isConfigured = File.Exists(Path.Combine(workingDirectory, ".env")) && File.Exists(Path.Combine(workingDirectory, "Caddyfile"));

            var isRunning = false;
            var runningCount = 0;
            var totalCount = 0;

            if (isConfigured)
            {
                List<Models.DockerComposePsEntry> entries;
                if (!initialStatusShown)
                {
                    (_, entries) = await StatusCommand.RenderStatusAsync(workingDirectory, CancellationToken.None);
                    initialStatusShown = true;
                }
                else
                {
                    entries = await DockerComposeService.GetPsAsync(workingDirectory, CancellationToken.None);
                }

                var serviceEntries = entries.Where(entry => !DockerComposeService.IsOneShotService(entry.Service)).ToList();
                runningCount = serviceEntries.Count(entry => string.Equals(entry.State, "running", StringComparison.OrdinalIgnoreCase));
                totalCount = serviceEntries.Count;
                isRunning = runningCount > 0;
            }

            var updateLabel = availableUpdate is not null
                ? $"Update Server [bold yellow]({Markup.Escape(availableUpdate)} available!)[/]"
                : "Update Server";

            List<string> choices = isConfigured
                ? [
                    isRunning ? "Stop Server" : "Start Server",
                    "View Logs",
                    updateLabel,
                    "Configuration",
                    "Tools & Maintenance",
                    "About",
                    "Exit",
                ]
                : [
                    "First-Time Setup",
                    updateLabel,
                    "Tools & Maintenance",
                    "About",
                    "Exit",
                ];

            var promptTitle = isConfigured
                ? isRunning
                    ? $"[bold cyan]What would you like to do?[/] [grey]([/][green]Running[/] [grey]- {runningCount}/{totalCount} containers)[/]"
                    : "[bold cyan]What would you like to do?[/] [grey]([/][yellow]Stopped[/][grey])[/]"
                : "[bold cyan]What would you like to do?[/]";

            AnsiConsole.WriteLine();
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title(promptTitle)
                    .AddChoices(choices)
                    .WrapAround());

            AnsiConsole.WriteLine();

            if (choice is "Exit")
            {
                return 0;
            }

            if (choice is "First-Time Setup")
            {
                var setupCode = await SetupCommand.RunAsync(workingDirectory, new SetupSettings(), CancellationToken.None, showBanner: false);
                if (setupCode is 0)
                {
                    initialStatusShown = true;
                }
            }
            else if (choice is "Start Server")
            {
                await StartCommand.RunAsync(workingDirectory, noWait: false, CancellationToken.None);
            }
            else if (choice is "Stop Server")
            {
                await StopCommand.RunAsync(workingDirectory, CancellationToken.None);
            }
            else if (choice.StartsWith("Update Server", StringComparison.Ordinal))
            {
                var code = await UpdateCommand.RunAsync(workingDirectory, new UpdateSettings(), CancellationToken.None);
                if (code is 0)
                {
                    availableUpdate = null;
                }

                if (!string.IsNullOrWhiteSpace(UpdateService.UpdatedCliPath))
                {
                    return await UpdateService.RelaunchInteractiveCliAsync(UpdateService.UpdatedCliPath);
                }
            }
            else if (choice is "Configuration")
            {
                await ConfigMenu.RunAsync(workingDirectory, CancellationToken.None);
            }
            else if (choice is "Tools & Maintenance")
            {
                await RunToolsMenuAsync(workingDirectory, isConfigured);
            }
            else if (choice is "About")
            {
                await AboutCommand.RunAsync(workingDirectory, CancellationToken.None);
            }
            else if (choice is "View Logs")
            {
                var service = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("Which service logs do you want to view?")
                        .AddChoices("All services", "web-portal", "caddy", "api-server", "auth-server", "locator", "cdn", "buildplate-launcher", "postgres"));

                var logScope = AnsiConsole.Prompt(
                    new SelectionPrompt<string>()
                        .Title("How many log lines to show?")
                        .AddChoices("Last 100 lines (follow)", "All logs (follow)", "All logs (no follow)"));

                using var tokenSource = new CancellationTokenSource();
                ConsoleCancelEventHandler cancelHandler = (_, args) =>
                {
                    args.Cancel = true;
                    tokenSource.Cancel();
                };
                Console.CancelKeyPress += cancelHandler;
                try
                {
                    await LogsCommand.RunAsync(
                        workingDirectory,
                        service is "All services" ? null : service,
                        showAll: logScope.StartsWith("All logs", StringComparison.Ordinal),
                        follow: !logScope.Contains("no follow", StringComparison.Ordinal),
                        cancellationToken: tokenSource.Token);
                }
                catch (OperationCanceledException)
                {
                    // User pressed Ctrl+C to stop viewing logs
                }
                finally
                {
                    Console.CancelKeyPress -= cancelHandler;
                }
            }
        }
    }

    private static async Task RunToolsMenuAsync(string workingDirectory, bool isConfigured)
    {
        while (true)
        {
            List<string> choices = [];
            if (isConfigured)
            {
                choices.Add("Reset Admin Password");
            }

            choices.Add("Migrate Pre-1.0 Data");

            if (isConfigured && SystemdService.IsSystemdAvailable())
            {
                choices.Add("Systemd Service");
            }

            choices.Add("Back");

            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold cyan]Tools & Maintenance[/]")
                    .AddChoices(choices)
                    .WrapAround());

            AnsiConsole.WriteLine();

            if (choice is "Back")
            {
                return;
            }

            if (choice is "Reset Admin Password")
            {
                await ResetPasswordCommand.RunAsync(workingDirectory, passwordArg: null, CancellationToken.None);
            }
            else if (choice is "Migrate Pre-1.0 Data")
            {
                await MigrateCommand.RunAsync(workingDirectory, new MigrateSettings(), CancellationToken.None);
            }
            else if (choice is "Systemd Service")
            {
                await ServiceCommand.RunInteractiveMenuAsync(workingDirectory, CancellationToken.None);
            }

            AnsiConsole.WriteLine();
        }
    }

    private static async Task<string?> ShowUpdateBannerIfUpdateAvailableAsync(string workingDirectory)
    {
        var notice = await UpdateService.GetAvailableUpdateNoticeAsync(workingDirectory);
        if (notice is null)
        {
            return null;
        }

        var installed = await UpdateService.LoadInstalledManifestAsync(workingDirectory);
        var current = installed?.Version ?? "current";

        var updateInstruction = IsInteractiveMenu
            ? "Select [bold green]Update Server[/] to update."
            : "Run [bold green]solace update[/] to update (or [bold]solace update --notes[/] to view release notes).";

        var noticeLine = notice.HasBreakingChanges
            ? "\n[bold red]Includes breaking changes[/] — review before updating."
            : notice.HasUpgradeNotes
                ? "\n[bold yellow]Includes upgrade notes[/] — review before updating."
                : string.Empty;

        AnsiConsole.Write(new Panel(
            $"A new version of Solace is available: [cyan]{Markup.Escape(current)}[/] -> [bold green]{Markup.Escape(notice.LatestTag)}[/]" +
            noticeLine + "\n" +
            updateInstruction)
        {
            Header = new PanelHeader("[bold yellow] Update Available [/]"),
            Border = BoxBorder.Rounded,
        });
        AnsiConsole.WriteLine();

        return notice.LatestTag;
    }
}
