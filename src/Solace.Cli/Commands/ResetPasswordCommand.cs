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

        command.SetAction(async (parseResult, cancellationToken) => await RunAsync(Environment.CurrentDirectory, parseResult.GetValue(passwordOption), cancellationToken));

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

        // Pass WEBPORTAL_ADMINACCOUNTPASSWORD transiently (never written to .env)
        var transientEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WEBPORTAL_ADMINACCOUNTPASSWORD"] = newPassword,
        };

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

        await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .StartAsync("Waiting for web-portal to apply password reset...", async _ =>
            {
                var deadline = DateTimeOffset.UtcNow.AddSeconds(45);
                while (DateTimeOffset.UtcNow < deadline && !cancellationToken.IsCancellationRequested)
                {
                    var ps = await DockerComposeService.GetPsAsync(workingDirectory, cancellationToken);
                    var webPortal = ps.FirstOrDefault(e => string.Equals(e.Service, "web-portal", StringComparison.OrdinalIgnoreCase));
                    if (webPortal is not null &&
                        string.Equals(webPortal.State, "running", StringComparison.OrdinalIgnoreCase) &&
                        (string.IsNullOrEmpty(webPortal.Health) || string.Equals(webPortal.Health, "healthy", StringComparison.OrdinalIgnoreCase)))
                    {
                        // Give EnsureOwnerAccountExists a moment to finish if no healthcheck is defined
                        await Task.Delay(3000, cancellationToken);
                        break;
                    }

                    await Task.Delay(1500, cancellationToken);
                }
            });

        // Recreate web-portal without the transient password env var so it isn't left in container inspect
        await DockerComposeService.RunComposeCaptureAsync(
            workingDirectory,
            ["up", "-d", "--no-deps", "--force-recreate", "web-portal"],
            cancellationToken: cancellationToken);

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
