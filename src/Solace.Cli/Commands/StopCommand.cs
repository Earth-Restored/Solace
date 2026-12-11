using System.CommandLine;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static class StopCommand
{
    public static Command CreateCommand()
    {
        var command = new Command("stop", "Stop the Solace server.");
        command.SetAction(async (_, cancellationToken) =>
            await RunAsync(Environment.CurrentDirectory, cancellationToken));
        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        AnsiConsole.MarkupLine("[cyan]Stopping Solace containers...[/]");
        var exitCode = await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["down"], cancellationToken: cancellationToken);
        if (exitCode is 0)
        {
            AnsiConsole.MarkupLine("[bold green]Solace stopped.[/]");
        }

        return exitCode;
    }
}
