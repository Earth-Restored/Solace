using System.CommandLine;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class ResetPasswordCommand
{
    public static Command CreateCommand()
    {
        var passwordOption = new Option<string?>("--password", "-p")
        {
            Description = "New password for admin@solace.com (prompts if omitted)",
        };

        var command = new Command("reset-password", "Reset the admin@solace.com password")
        {
            passwordOption,
        };

        command.SetAction(async (parseResult, cancellationToken) => await RunAsync(InstallDirectory.Resolve(), parseResult.GetValue(passwordOption), cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, string? passwordArg, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        string newPassword;
        if (!string.IsNullOrWhiteSpace(passwordArg))
        {
            var error = CryptoHelper.ValidateIdentityPassword(passwordArg);
            if (error is not null)
            {
                AnsiConsole.MarkupLine($"[bold red]Invalid password:[/] {Markup.Escape(error)}");
                return 1;
            }

            newPassword = passwordArg;
        }
        else
        {
            var entered = AnsiConsole.Prompt(
                new TextPrompt<string>("Enter new password for [cyan]admin@solace.com[/] (press Enter to auto-generate):")
                    .Secret()
                    .AllowEmpty()
                    .Validate(prompt =>
                    {
                        if (string.IsNullOrEmpty(prompt))
                        {
                            return ValidationResult.Success();
                        }

                        var validationError = CryptoHelper.ValidateIdentityPassword(prompt);
                        return validationError is null
                            ? ValidationResult.Success()
                            : ValidationResult.Error($"[red]{Markup.Escape(validationError)}[/]");
                    }));

            newPassword = string.IsNullOrEmpty(entered)
                ? CryptoHelper.GenerateIdentityPassword(20)
                : entered;
        }

        if (!await DockerComposeService.IsStackRunningAsync(workingDirectory, cancellationToken))
        {
            var notRunningInstruction = Program.IsInteractiveMenu
                ? "Select [bold green]Start Server[/] first, then select [bold green]Tools & Maintenance[/] -> [bold green]Reset Admin Password[/]."
                : "Start the server first with [bold green]solace start[/], then run [bold green]solace reset-password[/].";
            AnsiConsole.MarkupLine($"[bold yellow]Solace containers are not running.[/] {notRunningInstruction}");
            return 1;
        }

        // Pass WEBPORTAL_ADMINACCOUNTPASSWORD transiently (never written to .env)
        var transientEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WEBPORTAL_ADMINACCOUNTPASSWORD"] = newPassword,
        };

        var sinceTimestamp = TimeProvider.System.GetUtcNow().AddSeconds(-2).ToString("O");

        AnsiConsole.MarkupLine("[cyan]Applying new password to web-portal...[/]");
        var upCode = await DockerComposeService.RunComposeStreamingAsync(
            workingDirectory,
            ["up", "-d", "--no-deps", "--force-recreate", "web-portal"],
            extraEnvironment: transientEnv,
            cancellationToken: cancellationToken);

        if (upCode is not 0)
        {
            AnsiConsole.MarkupLine("[bold red]Failed to restart web-portal with the new password.[/]");
            return upCode;
        }

        var resetConfirmed = false;
        string? resetFailure = null;

        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .StartAsync("Waiting for web-portal to apply password reset...", async _ =>
            {
                var deadline = TimeProvider.System.GetUtcNow().AddSeconds(60);
                while (TimeProvider.System.GetUtcNow() < deadline && !cancellationToken.IsCancellationRequested)
                {
                    var (logCode, stdout, stderr) = await DockerComposeService.RunComposeCaptureAsync(
                        workingDirectory,
                        ["logs", "--no-color", "--since", sinceTimestamp, "web-portal"],
                        cancellationToken: cancellationToken);

                    if (logCode is 0)
                    {
                        var combined = stdout + "\n" + stderr;
                        if (combined.Contains("Initial owner account password updated!", StringComparison.Ordinal) ||
                            combined.Contains("SETUP: Initial owner account created!", StringComparison.Ordinal))
                        {
                            resetConfirmed = true;
                            return;
                        }

                        if (combined.Contains("Failed to update initial owner user password", StringComparison.Ordinal) ||
                            combined.Contains("Failed to create initial owner user", StringComparison.Ordinal))
                        {
                            resetFailure = Program.IsInteractiveMenu
                                ? "web-portal rejected the password (select 'View Logs' -> 'web-portal' for details)."
                                : "web-portal rejected the password (check `solace logs web-portal` for details).";
                            return;
                        }
                    }

                    await Task.Delay(1500, cancellationToken);
                }
            });

        // Always recreate web-portal without the transient password env var so it isn't left in container inspect
        await DockerComposeService.RunComposeCaptureAsync(
            workingDirectory,
            ["up", "-d", "--no-deps", "--force-recreate", "web-portal"],
            cancellationToken: CancellationToken.None);

        if (resetFailure is not null)
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] {Markup.Escape(resetFailure)}");
            return 1;
        }

        if (!resetConfirmed)
        {
            var logsHint = Program.IsInteractiveMenu
                ? "Select [bold green]View Logs[/] -> [cyan]web-portal[/] for details."
                : "Check `solace logs web-portal`.";
            AnsiConsole.MarkupLine($"[bold yellow]Timed out waiting for web-portal to confirm the password reset.[/] {logsHint}");
            return 1;
        }

        AnsiConsole.Write(new Panel(
            $"Email:    [cyan]admin@solace.com[/]\n" +
            $"Password: [bold white]{Markup.Escape(newPassword)}[/]")
        {
            Header = new PanelHeader("[bold green] Admin Password Reset [/]"),
            Border = BoxBorder.Rounded,
        });

        return 0;
    }
}
