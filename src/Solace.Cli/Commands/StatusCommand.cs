using System.CommandLine;
using Solace.Cli.Models;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class StatusCommand
{
    private static readonly HashSet<string> OneShotServices = new(["buildplate-server-setup", "db-setup"], StringComparer.OrdinalIgnoreCase);

    public static Command CreateCommand()
    {
        var command = new Command("status", "Show container status, version, endpoints, and optional asset checks.");
        command.SetAction(async (_, cancellationToken) =>
            await RunAsync(InstallDirectory.Resolve(), cancellationToken));
        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var manifest = await UpdateService.LoadInstalledManifestAsync(workingDirectory, cancellationToken);
        var env = await EnvFile.LoadOrCreateAsync(Path.Combine(workingDirectory, ".env"), cancellationToken);

        var infoGrid = new Grid()
            .AddColumn()
            .AddColumn()
            .AddRow("[grey]Version:[/]", manifest is not null ? $"[cyan]{Markup.Escape(manifest.Version)}[/] ([grey]{Markup.Escape(manifest.Channel)}[/])" : "[grey]unknown[/]")
            .AddRow("[grey]Platform:[/]", $"[cyan]{Markup.Escape(UpdateService.GetCurrentRid())}[/]")
            .AddRow("[grey]Web Portal:[/]", Markup.Escape(env.GetOrDefault("SHARED_PUBLICENDPOINTS_WEBPORTAL", "(not configured)")!))
            .AddRow("[grey]Locator:[/]", Markup.Escape(env.GetOrDefault("SHARED_PUBLICENDPOINTS_LOCATOR", "(not configured)")!))
            .AddRow("[grey]Auth Server:[/]", Markup.Escape(env.GetOrDefault("SHARED_PUBLICENDPOINTS_AUTHSERVER", "(not configured)")!));

        var genoaDir = Path.Combine(workingDirectory, "staticdata", "resourcepacks", "genoa");
        var genoaStatus = CheckGenoaResourcePack(genoaDir);
        var mcAssetsDir = Path.Combine(workingDirectory, "staticdata", "resourcepacks", "java", "1. minecraft", "assets");
        var mcAssetsPresent = Directory.Exists(mcAssetsDir) && Directory.EnumerateFileSystemEntries(mcAssetsDir).Any();

        infoGrid.AddRow("[grey]Genoa Resource Pack:[/]", genoaStatus);
        infoGrid.AddRow("[grey]MC 1.20.5 Assets:[/]", mcAssetsPresent ? "[green]Present[/]" : "[grey]Not extracted (optional)[/]");

        var systemdUnit = await SystemdService.FindInstalledUnitAsync(workingDirectory, cancellationToken);
        if (systemdUnit is not null)
        {
            var systemdStatus = await SystemdService.GetUnitStatusAsync(systemdUnit, cancellationToken);
            var activeColor = systemdStatus.IsActive ? "green" : "yellow";
            var scopeLabel = systemdUnit.Scope is SystemdScope.User ? "user" : "system";
            infoGrid.AddRow(
                "[grey]Systemd Service:[/]",
                $"[{activeColor}]{Markup.Escape(systemdStatus.ActiveState)}[/] ([grey]{Markup.Escape(systemdStatus.UnitFileState)}, {scopeLabel}: {Markup.Escape(systemdUnit.ServiceName)}.service[/])");
        }

        AnsiConsole.Write(new Panel(infoGrid)
        {
            Header = new PanelHeader("[bold cyan] Solace Installation [/]"),
            Border = BoxBorder.Rounded,
        });
        AnsiConsole.WriteLine();

        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        var entries = await DockerComposeService.GetPsAsync(workingDirectory, cancellationToken);
        if (entries.Count is 0)
        {
            var startInstruction = Program.IsInteractiveMenu
                ? "Select [bold green]Start Server[/] to start the server."
                : "Run [bold green]solace start[/] to start the server.";
            AnsiConsole.MarkupLine($"[yellow]No Solace containers are currently created.[/] {startInstruction}");
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Service[/]")
            .AddColumn("[bold]State[/]")
            .AddColumn("[bold]Status[/]");

        foreach (var entry in entries.OrderBy(e => e.Service, StringComparer.Ordinal))
        {
            string stateMarkup;
            string statusMarkup;

            if (IsExpectedCleanExit(entry))
            {
                stateMarkup = "[cyan]completed[/]";
                statusMarkup = $"{Markup.Escape(entry.Status)} [grey](one-shot)[/]";
            }
            else
            {
                var stateColor = entry.State.ToLowerInvariant() switch
                {
                    "running" => "green",
                    "exited" or "dead" => "red",
                    _ => "yellow",
                };

                stateMarkup = $"[{stateColor}]{Markup.Escape(entry.State)}[/]";
                statusMarkup = Markup.Escape(entry.Status);
            }

            table.AddRow(
                Markup.Escape(entry.Service),
                stateMarkup,
                statusMarkup);
        }

        AnsiConsole.Write(table);
        return 0;
    }

    private static bool IsExpectedCleanExit(DockerComposePsEntry entry) => OneShotServices.Contains(entry.Service) &&
        string.Equals(entry.State, "exited", StringComparison.OrdinalIgnoreCase) &&
        (entry.ExitCode is 0 ||
         (entry.ExitCode is null && entry.Status.StartsWith("Exited (0)", StringComparison.OrdinalIgnoreCase)));

    private static string CheckGenoaResourcePack(string genoaDir)
    {
        if (!Directory.Exists(genoaDir))
        {
            return "[yellow]Missing[/]";
        }

        var files = Directory.GetFiles(genoaDir);
        if (files.Length is 0)
        {
            return "[yellow]Missing[/]";
        }

        var maxBytes = files.Max(f => new FileInfo(f).Length);
        return maxBytes > 1_000_000
            ? "[green]Installed[/]"
            : "[yellow]Placeholder only (optional: replace with Wayback Machine pack)[/]";
    }
}
