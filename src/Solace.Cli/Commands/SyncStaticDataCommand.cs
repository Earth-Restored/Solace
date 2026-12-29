using System.CommandLine;
using System.Text.Json;
using Solace.Cli.Models;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class SyncStaticDataCommand
{
    public const string CommandName = "sync-staticdata";
    public const string SourceOptionName = "--source";
    public const string WorkingDirOptionName = "--working-dir";
    public const string NewManifestOptionName = "--new-manifest";

    public static Command CreateCommand()
    {
        var sourceOption = new Option<string>(SourceOptionName)
        {
            Description = "Path to the staged staticdata directory.",
            Required = true,
        };
        var workingDirOption = new Option<string>(WorkingDirOptionName)
        {
            Description = "Path to the Solace installation directory.",
            Required = true,
        };
        var newManifestOption = new Option<string>(NewManifestOptionName)
        {
            Description = "Path to the staged release.json manifest.",
            Required = true,
        };

        var command = new Command(CommandName, "Sync static data from a staged release directory (internal).")
        {
            sourceOption,
            workingDirOption,
            newManifestOption,
        };
        command.Hidden = true;

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            var source = parseResult.GetValue(sourceOption)!;
            var workingDir = parseResult.GetValue(workingDirOption)!;
            var newManifestPath = parseResult.GetValue(newManifestOption)!;

            return await RunAsync(source, workingDir, newManifestPath, cancellationToken);
        });

        return command;
    }

    public static async Task<int> RunAsync(string sourceStaticDataDir, string workingDirectory, string newManifestPath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(sourceStaticDataDir))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Staged staticdata directory not found: [yellow]{Markup.Escape(sourceStaticDataDir)}[/].");
            return 1;
        }

        if (!File.Exists(newManifestPath))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Staged release manifest not found: [yellow]{Markup.Escape(newManifestPath)}[/].");
            return 1;
        }

        ReleaseManifest? newManifest;
        await using (var manifestStream = File.OpenRead(newManifestPath))
        {
            newManifest = await JsonSerializer.DeserializeAsync(manifestStream, CliJsonContext.Default.ReleaseManifest, cancellationToken);
        }

        if (newManifest is null)
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Could not parse release manifest at [yellow]{Markup.Escape(newManifestPath)}[/].");
            return 1;
        }

        var installedManifest = await UpdateService.LoadInstalledManifestAsync(workingDirectory, cancellationToken);
        await SyncWithProgressAsync(sourceStaticDataDir, workingDirectory, installedManifest, newManifest);
        return 0;
    }

    public static async Task<StaticDataMergeResult> SyncWithProgressAsync(string sourceStaticDataDir, string workingDirectory, ReleaseManifest? installedManifest, ReleaseManifest newManifest)
    {
        StaticDataMergeResult? result = null;
        await ConsoleProgress.CreateTaskProgress()
            .StartAsync(ctx =>
            {
                var syncTask = ctx.AddTask("Syncing staticdata");
                var mergeResult = StaticDataMerger.Merge(
                    sourceStaticDataDir,
                    Path.Combine(workingDirectory, "staticdata"),
                    installedManifest,
                    newManifest,
                    baseJsonArchivePath: StaticDataMerger.GetBaseJsonArchivePath(workingDirectory),
                    onTotalKnown: total => syncTask.MaxValue = int.Max(1, total),
                    onItemProcessed: () => syncTask.Increment(1));

                syncTask.Value = syncTask.MaxValue;
                syncTask.Description = mergeResult.Merged > 0
                    ? $"[green]Synced staticdata[/] ({mergeResult.Copied} updated, {mergeResult.Merged} merged, {mergeResult.Deleted} removed, {mergeResult.Preserved} preserved)"
                    : $"[green]Synced staticdata[/] ({mergeResult.Copied} updated, {mergeResult.Deleted} removed, {mergeResult.Preserved} preserved)";
                syncTask.StopTask();
                result = mergeResult;
                return Task.CompletedTask;
            });

        return result!;
    }
}
