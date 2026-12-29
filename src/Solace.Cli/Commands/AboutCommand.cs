using System.CommandLine;
using System.Reflection;
using Solace.Cli.Models;
using Solace.Cli.Services;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Solace.Cli.Commands;

internal static class AboutCommand
{
    public static Command CreateCommand()
    {
        var command = new Command("about", "Show information about Solace, version, and legal disclaimer.");
        command.SetAction(async (_, cancellationToken) =>
            await RunAsync(InstallDirectory.Resolve(), cancellationToken));
        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        var manifest = await UpdateService.LoadInstalledManifestAsync(workingDirectory, cancellationToken);
        Render(AnsiConsole.Console, GetCliVersion(), manifest);
        return 0;
    }

    internal static void Render(IAnsiConsole console, string cliVersion, ReleaseManifest? installedManifest)
    {
        var originsRows = new List<IRenderable>
        {
            new Markup("[bold green]Solace[/]"),
            new Markup("A replacement server software for [bold]Minecraft Earth™[/]."),
            new Rule { Style = new Style(Color.Grey) },
            new Markup("[bold]Project Origins[/]"),
            new Markup("Based on the original [link=https://github.com/Project-Genoa/Vienna][cyan underline]Vienna[/][/] project [grey](https://github.com/Project-Genoa/Vienna)[/]."),
            new Markup("Developed by [link=https://github.com/BitcoderCZ][bold cyan underline]Bitcoder[/][/] [grey](https://github.com/BitcoderCZ)[/]."),
            Text.Empty,
        };

        var versionGrid = new Grid()
            .AddColumn()
            .AddColumn()
            .AddRow("[grey]CLI Version:[/]", $"[bold cyan]{Markup.Escape(cliVersion)}[/]");

        if (installedManifest is not null)
        {
            versionGrid.AddRow(
                "[grey]Installed Server:[/]",
                $"[cyan]{Markup.Escape(installedManifest.Version)}[/] [grey]({Markup.Escape(installedManifest.Channel)})[/]");
        }

        originsRows.Add(versionGrid);
        originsRows.Add(Text.Empty);
        originsRows.Add(new Markup("Report Bug / Request Feature: [cyan link]https://github.com/Earth-Restored/Solace/issues/new/choose[/]"));

        console.Write(new Panel(new Rows(originsRows))
        {
            Header = new PanelHeader("[bold cyan] About Solace [/]"),
            Border = BoxBorder.Rounded,
            Padding = new Padding(2, 1),
            Expand = true,
        });

        console.WriteLine();

        var disclaimerRows = new Rows(
            new Markup(
                "Solace is an independent, community-driven project and is [bold]not affiliated with, " +
                "authorized, maintained, endorsed, or sponsored[/] by Microsoft Corporation, Mojang " +
                "Studios, or any of their affiliates or subsidiaries. " +
                "[italic]Minecraft Earth™[/] is a trademark of Microsoft Corporation."),
            Text.Empty,
            new Markup(
                "All trademarks and registered trademarks are the property of their respective owners. " +
                "This software is provided solely for educational, research, and archival purposes to restore " +
                "functionality to a discontinued service."),
            Text.Empty,
            new Markup(
                "This project is provided \"as-is\" without any warranty of any kind, express or implied. In no event " +
                "shall the authors be held liable for any claim, damages, or other liability."));

        console.Write(new Panel(disclaimerRows)
        {
            Header = new PanelHeader("[bold yellow] Legal Disclaimer [/]"),
            Border = BoxBorder.Rounded,
            Padding = new Padding(2, 1),
            Expand = true,
        });
    }

    internal static string GetCliVersion(Assembly? assembly = null)
    {
        assembly ??= typeof(AboutCommand).Assembly;
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+', StringComparison.Ordinal);
            if (plusIndex >= 0)
            {
                infoVersion = infoVersion[..plusIndex];
            }

            if (infoVersion.Length > 1 && (infoVersion[0] is 'v' or 'V') && char.IsAsciiDigit(infoVersion[1]))
            {
                infoVersion = infoVersion[1..];
            }

            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                return infoVersion;
            }
        }

        var version = assembly.GetName().Version;
        return version is not null ? version.ToString(3) : "0.0.0";
    }
}
