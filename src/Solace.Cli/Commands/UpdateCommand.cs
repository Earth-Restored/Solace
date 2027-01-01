using System.CommandLine;
using Solace.Cli.Models;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

#pragma warning disable MA0048 // Settings and command share a file
internal sealed class UpdateSettings
{
    public bool IncludePrerelease { get; init; }
    public bool ForceStable { get; init; }
    public string? Tag { get; init; }
    public bool AutoConfirm { get; init; }
    public bool ShowNotesOnly { get; init; }
    public UpdateMode? UpdateMode { get; init; }
}

internal static class UpdateCommand
{
    public static Command CreateCommand()
    {
        var prereleaseOption = new Option<bool>("--prerelease") { Description = "Include pre-releases (e.g. dev builds)" };
        var stableOption = new Option<bool>("--stable") { Description = "Switch back to stable releases only" };
        var tagOption = new Option<string?>("--tag") { Description = "Update to a specific GitHub release tag (e.g. v1.1.0-dev.1)" };
        var yesOption = new Option<bool>("--yes", "-y") { Description = "Skip confirmation prompts" };
        var notesOption = new Option<bool>("--notes", "--release-notes") { Description = "View full release notes without updating" };
        var updateModeOption = new Option<string?>("--update-mode")
        {
            Arity = ArgumentArity.ZeroOrOne,
            Description = "Update mode: check (only check and print versions), only-if-newer (default), or always",
        };

        var command = new Command("update", "Update Solace")
        {
            prereleaseOption,
            stableOption,
            tagOption,
            yesOption,
            notesOption,
            updateModeOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
        {
            if (!TryResolveUpdateMode(parseResult, updateModeOption, out var updateMode))
            {
                return 1;
            }

            var settings = new UpdateSettings
            {
                IncludePrerelease = parseResult.GetValue(prereleaseOption),
                ForceStable = parseResult.GetValue(stableOption),
                Tag = parseResult.GetValue(tagOption),
                AutoConfirm = parseResult.GetValue(yesOption),
                ShowNotesOnly = parseResult.GetValue(notesOption),
                UpdateMode = updateMode,
            };

            return await RunAsync(InstallDirectory.Resolve(), settings, cancellationToken);
        });

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, UpdateSettings settings, CancellationToken cancellationToken)
    {
        var installed = await UpdateService.LoadInstalledManifestAsync(workingDirectory, cancellationToken);
        var includePrerelease = !settings.ForceStable &&
            (settings.IncludePrerelease || string.Equals(installed?.Channel, "prerelease", StringComparison.OrdinalIgnoreCase));

        var rangeInstalledVersion = settings.ShowNotesOnly && !string.IsNullOrWhiteSpace(settings.Tag)
            ? null
            : installed?.Version;

        var resolution = await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .StartAsync("Checking GitHub Releases...", async _ =>
                await UpdateService.FetchTargetReleaseWithRangeAsync(includePrerelease, settings.Tag, rangeInstalledVersion, cancellationToken));

        if (resolution is null)
        {
            if (!string.IsNullOrWhiteSpace(settings.Tag))
            {
                AnsiConsole.MarkupLine($"[bold red]Could not find release '{Markup.Escape(settings.Tag)}' on GitHub.[/]");
            }
            else
            {
                var channelLabel = includePrerelease ? "release or pre-release" : "stable release";
                AnsiConsole.MarkupLine($"[bold yellow]No compatible {channelLabel} (>= 1.0.0) with assets for [cyan]{Markup.Escape(UpdateService.GetCurrentRid())}[/] is available yet.[/]");
                if (!includePrerelease)
                {
                    var prereleaseTip = Program.IsInteractiveMenu
                        ? "[grey]Tip: run 'solace update --prerelease' to check pre-releases.[/]"
                        : "[grey]Tip: pass --prerelease to check pre-releases.[/]";
                    AnsiConsole.MarkupLine(prereleaseTip);
                }
            }

            return 1;
        }

        var targetRelease = resolution.TargetRelease;
        var releasesInRange = resolution.ReleasesInRange;

        if (string.IsNullOrWhiteSpace(settings.Tag) && installed is not null && !string.IsNullOrWhiteSpace(installed.Version))
        {
            var installedChannel = string.Equals(installed.Channel, "prerelease", StringComparison.OrdinalIgnoreCase)
                ? "prerelease"
                : "stable";
            var checkedChannel = includePrerelease ? "prerelease" : "stable";
            if (string.Equals(installedChannel, checkedChannel, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var cachedNotices = ReleaseNotesParser.CollectForReleases(releasesInRange);
                    var freshCache = new UpdateCheckCache(
                        TimeProvider.System.GetUtcNow(),
                        targetRelease.TagName,
                        targetRelease.HtmlUrl,
                        checkedChannel,
                        HasBreakingChanges: cachedNotices.Any(notice => notice.Notices.HasBreakingChanges),
                        HasUpgradeNotes: cachedNotices.Any(notice => notice.Notices.HasUpgradeNotes),
                        InstalledVersion: installed.Version);
                    await UpdateService.SaveUpdateCheckCacheAsync(workingDirectory, freshCache, cancellationToken);
                }
                catch
                {
                }
            }
        }

        if (SemVer.TryParse(targetRelease.TagName, out var targetVersion) && !targetVersion.IsCliCompatible)
        {
            AnsiConsole.MarkupLine($"[bold red]Release '{Markup.Escape(targetRelease.TagName)}' is a legacy pre-1.0 release and is not compatible with the Solace CLI.[/]");
            return 1;
        }

        if (settings.ShowNotesOnly)
        {
            IReadOnlyList<GitHubRelease> notesToDisplay = !string.IsNullOrWhiteSpace(settings.Tag)
                ? [targetRelease]
                : releasesInRange;
            ReleaseNotesRenderer.RenderFullReleaseNotes(AnsiConsole.Console, notesToDisplay);
            return 0;
        }

        var currentVersion = installed?.Version ?? "unknown";
        var isSameVersion = string.Equals(currentVersion, targetRelease.TagName, StringComparison.OrdinalIgnoreCase);
        var isDowngrade = SemVer.TryParse(currentVersion, out var installedVersion) &&
            SemVer.TryParse(targetRelease.TagName, out var parsedTargetVersion) &&
            parsedTargetVersion.CompareTo(installedVersion) < 0;

        AnsiConsole.MarkupLine($"Installed version: [cyan]{Markup.Escape(currentVersion)}[/]");
        AnsiConsole.MarkupLine($"Target release:    [bold green]{Markup.Escape(targetRelease.TagName)}[/]{(targetRelease.Prerelease ? " [yellow](pre-release)[/]" : "")}");

        var notices = !isSameVersion && !isDowngrade
            ? ReleaseNotesParser.CollectForReleases(releasesInRange)
            : [];
        var hasBreakingChanges = notices.Any(notice => notice.Notices.HasBreakingChanges);

        if (notices.Count > 0)
        {
            ReleaseNotesRenderer.RenderNotices(AnsiConsole.Console, notices);
            AnsiConsole.WriteLine();
        }

        if (settings.UpdateMode is UpdateMode.Check)
        {
            if (isSameVersion || isDowngrade)
            {
                AnsiConsole.MarkupLine("[green]You are already up to date.[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[bold yellow]Update available![/] Run [bold green]solace update[/] to install [cyan]{Markup.Escape(targetRelease.TagName)}[/], or [bold]solace update --notes[/] to view full release notes.");
            }

            return 0;
        }

        if (isSameVersion && string.IsNullOrWhiteSpace(settings.Tag))
        {
            AnsiConsole.MarkupLine("[green]You are already on the latest version.[/]");
            if (settings.UpdateMode is UpdateMode.OnlyIfNewer)
            {
                return 0;
            }

            if (settings.UpdateMode is not UpdateMode.Always &&
                !settings.AutoConfirm &&
                !PromptWithReleaseNotes(
                    "What would you like to do?",
                    proceedLabel: "Re-install this release anyway",
                    proceedFirst: false,
                    releasesToShow: [targetRelease]))
            {
                return 0;
            }
        }
        else if (isDowngrade)
        {
            AnsiConsole.MarkupLine($"[bold yellow]Warning:[/] [cyan]{Markup.Escape(targetRelease.TagName)}[/] is older than your installed version [cyan]{Markup.Escape(currentVersion)}[/].");
            if (settings.UpdateMode is UpdateMode.OnlyIfNewer)
            {
                AnsiConsole.MarkupLine("[green]Skipping downgrade because --update-mode only-if-newer was specified.[/]");
                return 0;
            }

            if (settings.UpdateMode is not UpdateMode.Always &&
                !settings.AutoConfirm &&
                !PromptWithReleaseNotes(
                    "What would you like to do?",
                    proceedLabel: "Downgrade anyway",
                    proceedFirst: false,
                    releasesToShow: [targetRelease]))
            {
                return 0;
            }
        }
        else if (!settings.AutoConfirm)
        {
            var proceedLabel = hasBreakingChanges
                ? "Proceed with update (includes breaking changes)"
                : "Proceed with update";

            var promptTitle = $"Update Solace from [cyan]{Markup.Escape(currentVersion)}[/] to [bold green]{Markup.Escape(targetRelease.TagName)}[/]?";
            if (!PromptWithReleaseNotes(promptTitle, proceedLabel, proceedFirst: true, releasesToShow: releasesInRange))
            {
                return 0;
            }
        }

        var dockerReady = await DockerComposeService.EnsureDockerReadyAsync(cancellationToken);
        var wasRunning = dockerReady && await DockerComposeService.IsStackRunningAsync(workingDirectory, cancellationToken);

        var applied = await UpdateService.DownloadAndApplyReleaseAsync(
            workingDirectory,
            targetRelease,
            installed,
            cancellationToken);

        if (!applied)
        {
            return 1;
        }

        SetupCommand.EnsureBindMountPermissions(workingDirectory);

        if (!dockerReady)
        {
            AnsiConsole.MarkupLine($"[bold green]Files updated to {Markup.Escape(targetRelease.TagName)}![/]");
            var startInstruction = Program.IsInteractiveMenu
                ? "Start Docker and select [bold green]Start Server[/] to pull and start the updated containers."
                : "Start Docker and run [bold green]solace start[/] to pull and start the updated containers.";
            AnsiConsole.MarkupLine(startInstruction);
            return 0;
        }

        AnsiConsole.MarkupLine("[cyan]Pulling updated container images...[/]");
        var pullCode = await DockerComposeService.PullImagesWithRetryAsync(workingDirectory, cancellationToken);
        if (pullCode is not 0)
        {
            var retryInstruction = Program.IsInteractiveMenu
                ? "You can retry by selecting [bold green]Start Server[/]."
                : "You can retry with `solace start`.";
            AnsiConsole.MarkupLine($"[bold yellow]Warning:[/] `docker compose pull` exited with errors. {retryInstruction}");
            return pullCode;
        }

        if (wasRunning)
        {
            AnsiConsole.MarkupLine("[cyan]Restarting Solace with updated containers...[/]");
            var upCode = await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["up", "-d", "--remove-orphans"], cancellationToken: cancellationToken);
            if (upCode != 0)
            {
                return upCode;
            }
        }

        AnsiConsole.MarkupLine($"[bold green]Solace updated to {Markup.Escape(targetRelease.TagName)}![/]");
        if (!wasRunning)
        {
            var launchInstruction = Program.IsInteractiveMenu
                ? "Select [bold green]Start Server[/] when you're ready to launch the server."
                : "Run [bold green]solace start[/] when you're ready to launch the server.";
            AnsiConsole.MarkupLine(launchInstruction);
        }

        return 0;
    }

    private static bool TryResolveUpdateMode(ParseResult parseResult, Option<string?> option, out UpdateMode? updateMode)
    {
        if (parseResult.GetResult(option) is null)
        {
            updateMode = null;
            return true;
        }

        var rawValue = parseResult.GetValue(option);
        if (string.IsNullOrWhiteSpace(rawValue))
        {
            updateMode = UpdateMode.OnlyIfNewer;
            return true;
        }

        switch (rawValue.Trim().ToLowerInvariant())
        {
            case "check":
                updateMode = UpdateMode.Check;
                return true;
            case "only-if-newer":
            case "onlyifnewer":
            case "newer":
                updateMode = UpdateMode.OnlyIfNewer;
                return true;
            case "always":
                updateMode = UpdateMode.Always;
                return true;
            default:
                updateMode = null;
                AnsiConsole.MarkupLine($"[bold red]Error:[/] Invalid --update-mode value: [yellow]{Markup.Escape(rawValue)}[/]. Expected: check, only-if-newer, or always.");
                return false;
        }
    }

    private static bool PromptWithReleaseNotes(string title, string proceedLabel, bool proceedFirst, IReadOnlyList<GitHubRelease> releasesToShow)
    {
        const string ViewNotesChoice = "View full release notes";
        const string CancelChoice = "Cancel";

        List<string> choices = proceedFirst
            ? [proceedLabel, ViewNotesChoice, CancelChoice]
            : [CancelChoice, ViewNotesChoice, proceedLabel];

        while (true)
        {
            var choice = AnsiConsole.Prompt(
                new SelectionPrompt<string>()
                    .Title(title)
                    .AddChoices(choices)
                    .WrapAround());

            if (string.Equals(choice, ViewNotesChoice, StringComparison.Ordinal))
            {
                AnsiConsole.WriteLine();
                ReleaseNotesRenderer.RenderFullReleaseNotes(AnsiConsole.Console, releasesToShow);
                AnsiConsole.WriteLine();
                continue;
            }

            return string.Equals(choice, proceedLabel, StringComparison.Ordinal);
        }
    }
}
