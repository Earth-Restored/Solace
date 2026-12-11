using System.CommandLine;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class StatusCommand
{
    public static Command CreateCommand()
    {
        var command = new Command("status", "Show container status, version, endpoints, and optional asset checks.");
        command.SetAction(async (_, cancellationToken) =>
            await RunAsync(Environment.CurrentDirectory, cancellationToken));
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
            AnsiConsole.MarkupLine("[yellow]No Solace containers are currently created.[/] Run [bold green]solace start[/] to start the server.");
            return 0;
        }

        var table = new Table()
            .Border(TableBorder.Rounded)
            .AddColumn("[bold]Service[/]")
            .AddColumn("[bold]State[/]")
            .AddColumn("[bold]Status[/]");

        foreach (var entry in entries.OrderBy(e => e.Service, StringComparer.Ordinal))
        {
            var stateColor = entry.State.ToLowerInvariant() switch
            {
                "running" => "green",
                "exited" or "dead" => "red",
                _ => "yellow",
            };

            table.AddRow(
                Markup.Escape(entry.Service),
                $"[{stateColor}]{Markup.Escape(entry.State)}[/]",
                Markup.Escape(entry.Status));
        }

        AnsiConsole.Write(table);
        return 0;
    }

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
