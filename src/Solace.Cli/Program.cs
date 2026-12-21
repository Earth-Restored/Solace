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
        };

        return await rootCommand.Parse(args).InvokeAsync();
    }

    private static async Task<int> RunInteractiveMenuAsync()
    {
        IsInteractiveMenu = true;
        var workingDirectory = InstallDirectory.Resolve();

        AnsiConsole.Write(new FigletText("Solace").LeftJustified().Color(Color.Green));

        var availableUpdate = await ShowUpdateBannerIfUpdateAvailableAsync(workingDirectory);

        while (true)
        {
            var isConfigured = File.Exists(Path.Combine(workingDirectory, ".env")) &&
                               File.Exists(Path.Combine(workingDirectory, "Caddyfile"));

            var updateLabel = availableUpdate is not null
                ? $"Update Server [bold yellow]({Markup.Escape(availableUpdate)} available!)[/]"
                : "Update Server";

            List<string> choices = isConfigured
                ? [
                    "Start Server",
                    "Stop Server",
                    "Status & Connection Info",
                    updateLabel,
                    "Setup / Reconfigure",
                    "Reset Admin Password",
                    "View Logs",
                    "Migrate Pre-1.0 Data",
                ]
                : [
                    "First-Time Setup",
                    "Status & Connection Info",
                    updateLabel,
                    "Migrate Pre-1.0 Data",
                ];

            if (isConfigured && SystemdService.IsSystemdAvailable())
            {
                choices.Add("Systemd Service");
            }

            choices.Add("Exit");

            AnsiConsole.WriteLine();
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold cyan]What would you like to do?[/]")
                    .AddChoices(choices)
                    .WrapAround());

            AnsiConsole.WriteLine();

            if (choice is "Exit")
            {
                return 0;
            }

            if (choice is "First-Time Setup" or "Setup / Reconfigure")
            {
                await SetupCommand.RunAsync(workingDirectory, new SetupSettings(), CancellationToken.None, showBanner: false);
            }
            else if (choice is "Start Server")
            {
                await StartCommand.RunAsync(workingDirectory, noWait: false, CancellationToken.None);
            }
            else if (choice is "Stop Server")
            {
                await StopCommand.RunAsync(workingDirectory, CancellationToken.None);
            }
            else if (choice is "Status & Connection Info")
            {
                await StatusCommand.RunAsync(workingDirectory, CancellationToken.None);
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
            else if (choice is "Reset Admin Password")
            {
                await ResetPasswordCommand.RunAsync(workingDirectory, passwordArg: null, CancellationToken.None);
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
            else if (choice is "Migrate Pre-1.0 Data")
            {
                await MigrateCommand.RunAsync(workingDirectory, new MigrateSettings(), CancellationToken.None);
            }
            else if (choice is "Systemd Service")
            {
                await ServiceCommand.RunInteractiveMenuAsync(workingDirectory, CancellationToken.None);
            }
        }
    }

    private static async Task<string?> ShowUpdateBannerIfUpdateAvailableAsync(string workingDirectory)
    {
        var newerTag = await UpdateService.GetAvailableUpdateNoticeAsync(workingDirectory);
        if (newerTag is null)
        {
            return null;
        }

        var installed = await UpdateService.LoadInstalledManifestAsync(workingDirectory);
        var current = installed?.Version ?? "current";

        var updateInstruction = IsInteractiveMenu
            ? "Select [bold green]Update Server[/] to update."
            : "Run [bold green]solace update[/] to update.";

        AnsiConsole.Write(new Panel(
            $"A new version of Solace is available: [cyan]{Markup.Escape(current)}[/] -> [bold green]{Markup.Escape(newerTag)}[/]\n" +
            updateInstruction)
        {
            Header = new PanelHeader("[bold yellow] Update Available [/]"),
            Border = BoxBorder.Rounded,
        });
        AnsiConsole.WriteLine();

        return newerTag;
    }
}
