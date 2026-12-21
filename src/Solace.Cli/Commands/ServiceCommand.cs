using System.CommandLine;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class ServiceCommand
{
    public static Command CreateCommand()
    {
        var command = new Command("service", "Manage the systemd service for Solace (Linux only)")
        {
            CreateInstallCommand(),
            CreateUninstallCommand(),
            CreatePrintCommand(),
            CreateStatusCommand(),
        };

        return command;
    }

    private static Command CreateInstallCommand()
    {
        var userOption = new Option<bool>("--user")
        {
            Description = "Install as a user systemd service (~/.config/systemd/user) instead of a system service",
        };
        var nameOption = new Option<string?>("--name")
        {
            Description = "Systemd service name (default: solace)",
        };
        var runAsUserOption = new Option<string?>("--run-as")
        {
            Description = "Linux user account to run the system service as (ignored with --user)",
        };
        var noEnableOption = new Option<bool>("--no-enable")
        {
            Description = "Install the unit file without enabling auto-start on boot",
        };

        var command = new Command("install", "Install and enable a systemd service for Solace")
        {
            userOption,
            nameOption,
            runAsUserOption,
            noEnableOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!EnsureLinux())
            {
                return 1;
            }

            var scope = parseResult.GetValue(userOption) ? SystemdScope.User : SystemdScope.System;
            var serviceName = SystemdService.NormalizeServiceName(parseResult.GetValue(nameOption));
            var runAsUser = parseResult.GetValue(runAsUserOption);
            var enable = !parseResult.GetValue(noEnableOption);

            return await SystemdService.InstallAsync(
                InstallDirectory.Resolve(),
                scope,
                serviceName,
                enable,
                runAsUser,
                cancellationToken);
        });

        return command;
    }

    private static Command CreateUninstallCommand()
    {
        var userOption = new Option<bool?>("--user")
        {
            Description = "Uninstall a user systemd service (auto-detected if omitted)",
        };
        var nameOption = new Option<string?>("--name")
        {
            Description = "Systemd service name (auto-detected if omitted, default: solace)",
        };

        var command = new Command("uninstall", "Stop, disable, and remove the Solace systemd service")
        {
            userOption,
            nameOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!EnsureLinux())
            {
                return 1;
            }

            var workingDirectory = InstallDirectory.Resolve();
            var explicitUser = parseResult.GetValue(userOption);
            var explicitName = parseResult.GetValue(nameOption);

            if (explicitUser is null && string.IsNullOrWhiteSpace(explicitName))
            {
                var installed = await SystemdService.FindInstalledUnitAsync(workingDirectory, cancellationToken);
                if (installed is null)
                {
                    AnsiConsole.MarkupLine("[yellow]No installed Solace systemd service was found for this directory.[/]");
                    return 1;
                }

                return await SystemdService.UninstallAsync(workingDirectory, installed.Scope, installed.ServiceName, cancellationToken);
            }

            var scope = explicitUser is true ? SystemdScope.User : SystemdScope.System;
            var serviceName = SystemdService.NormalizeServiceName(explicitName);
            return await SystemdService.UninstallAsync(workingDirectory, scope, serviceName, cancellationToken);
        });

        return command;
    }

    private static Command CreatePrintCommand()
    {
        var userOption = new Option<bool>("--user")
        {
            Description = "Generate a user systemd unit instead of a system unit",
        };
        var nameOption = new Option<string?>("--name")
        {
            Description = "Systemd service name (default: solace)",
        };
        var runAsUserOption = new Option<string?>("--run-as")
        {
            Description = "Linux user account to run the system service as (ignored with --user)",
        };

        var command = new Command("print", "Print the generated systemd unit file to stdout")
        {
            userOption,
            nameOption,
            runAsUserOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var scope = parseResult.GetValue(userOption) ? SystemdScope.User : SystemdScope.System;
            var serviceName = SystemdService.NormalizeServiceName(parseResult.GetValue(nameOption));
            if (!SystemdService.IsValidServiceName(serviceName))
            {
                AnsiConsole.MarkupLine($"[bold red]Error:[/] Invalid systemd service name: [yellow]{Markup.Escape(serviceName)}[/]");
                return 1;
            }

            var workingDirectory = InstallDirectory.Resolve();
            var runAsUser = scope is SystemdScope.System
                ? (parseResult.GetValue(runAsUserOption) ?? await SystemdService.GetDefaultRunAsUserAsync(workingDirectory, cancellationToken))
                : null;

            var content = SystemdService.GenerateUnitFile(
                workingDirectory,
                scope,
                serviceName,
                runAsUser: runAsUser);

            Console.Write(content);
            return 0;
        });

        return command;
    }

    private static Command CreateStatusCommand()
    {
        var command = new Command("status", "Show systemd service status for this Solace installation");
        command.SetAction(async (_, cancellationToken) =>
        {
            if (!EnsureLinux())
            {
                return 1;
            }

            return await ShowStatusAsync(InstallDirectory.Resolve(), cancellationToken);
        });

        return command;
    }

    public static async Task<int> ShowStatusAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var unit = await SystemdService.FindInstalledUnitAsync(workingDirectory, cancellationToken);
        if (unit is null)
        {
            var installInstruction = Program.IsInteractiveMenu
                ? "Select [bold green]Install Systemd Service[/] to set one up."
                : "Run [bold green]solace service install[/] (or [bold green]solace service install --user[/]) to set one up.";
            AnsiConsole.MarkupLine($"[yellow]No systemd service is installed for this Solace directory.[/] {installInstruction}");
            return 0;
        }

        var status = await SystemdService.GetUnitStatusAsync(unit, cancellationToken);
        var stateColor = status.IsActive ? "green" : "yellow";
        var ctlPrefix = unit.Scope is SystemdScope.User ? "systemctl --user" : "sudo systemctl";

        var grid = new Grid()
            .AddColumn()
            .AddColumn()
            .AddRow("[grey]Service:[/]", $"[cyan]{Markup.Escape(unit.ServiceName)}.service[/]")
            .AddRow("[grey]Scope:[/]", unit.Scope is SystemdScope.User ? "user" : "system")
            .AddRow("[grey]Unit File:[/]", Markup.Escape(unit.UnitFilePath))
            .AddRow("[grey]Active State:[/]", $"[{stateColor}]{Markup.Escape(status.ActiveState)}[/]")
            .AddRow("[grey]Enabled State:[/]", Markup.Escape(status.UnitFileState))
            .AddRow("[grey]Commands:[/]", $"[grey]{ctlPrefix} start|stop|restart|status {Markup.Escape(unit.ServiceName)}[/]");

        AnsiConsole.Write(new Panel(grid)
        {
            Header = new PanelHeader("[bold cyan] Systemd Service [/]"),
            Border = BoxBorder.Rounded,
        });

        return 0;
    }

    public static async Task<int> PromptInstallAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var scopeChoice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("Choose [bold cyan]systemd service[/] scope:")
                .AddChoices(
                    "System service (/etc/systemd/system - starts on boot, requires sudo)",
                    "User service (~/.config/systemd/user - no sudo, uses linger)"));

        var scope = scopeChoice.StartsWith("User", StringComparison.Ordinal)
            ? SystemdScope.User
            : SystemdScope.System;

        string? runAsUser = null;
        if (scope is SystemdScope.System)
        {
            var defaultRunAsUser = await SystemdService.GetDefaultRunAsUserAsync(workingDirectory, cancellationToken) ?? "root";
            runAsUser = AnsiConsole.Prompt(
                new TextPrompt<string>("Linux user to run the service as:")
                    .DefaultValue(defaultRunAsUser)
                    .Validate(value => !string.IsNullOrWhiteSpace(value) && !value.Trim().Any(char.IsWhiteSpace)
                        ? ValidationResult.Success()
                        : ValidationResult.Error("[red]Enter a valid Linux username without spaces.[/]")))
                .Trim();
        }

        var enable = AnsiConsole.Confirm("Enable auto-start on boot?", defaultValue: true);

        return await SystemdService.InstallAsync(
            workingDirectory,
            scope,
            SystemdService.DefaultServiceName,
            enable,
            runAsUser,
            cancellationToken);
    }

    public static async Task<int> RunInteractiveMenuAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var installed = await SystemdService.FindInstalledUnitAsync(workingDirectory, cancellationToken);
        if (installed is null)
        {
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title("[bold cyan]Systemd Service[/]")
                    .AddChoices("Install Systemd Service", "Back"));

            if (choice is "Install Systemd Service")
            {
                return await PromptInstallAsync(workingDirectory, cancellationToken);
            }

            return 0;
        }

        await ShowStatusAsync(workingDirectory, cancellationToken);
        AnsiConsole.WriteLine();

        var action = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title("[bold cyan]Systemd Service Actions[/]")
                .AddChoices("Reinstall / Update Unit File", "Uninstall Systemd Service", "Back"));

        if (action is "Reinstall / Update Unit File")
        {
            return await PromptInstallAsync(workingDirectory, cancellationToken);
        }

        if (action is "Uninstall Systemd Service")
        {
            if (AnsiConsole.Confirm($"Remove [cyan]{Markup.Escape(installed.ServiceName)}.service[/]?", defaultValue: false))
            {
                return await SystemdService.UninstallAsync(workingDirectory, installed.Scope, installed.ServiceName, cancellationToken);
            }
        }

        return 0;
    }

    private static bool EnsureLinux()
    {
        if (!OperatingSystem.IsLinux())
        {
            AnsiConsole.MarkupLine("[bold yellow]Systemd service management is only supported on Linux.[/]");
            return false;
        }

        if (!SystemdService.IsSystemdAvailable())
        {
            AnsiConsole.MarkupLine("[bold red]Error:[/] systemd does not appear to be running on this system.");
            return false;
        }

        return true;
    }
}
