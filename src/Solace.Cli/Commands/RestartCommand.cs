using System.CommandLine;
using Solace.Cli.Services;

namespace Solace.Cli.Commands;

internal static class RestartCommand
{
    public static Command CreateCommand()
    {
        var serviceArg = new Argument<string?>("service")
        {
            Description = "Optional service name (e.g. web-portal, caddy)",
            Arity = ArgumentArity.ZeroOrOne,
        };

        var command = new Command("restart", "Restart all Solace containers or a single service")
        {
            serviceArg,
        };

        command.SetAction(async (parseResult, cancellationToken) => await RunAsync(Environment.CurrentDirectory, parseResult.GetValue(serviceArg), cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(string workingDirectory, string? service, CancellationToken cancellationToken)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        string[] args = string.IsNullOrWhiteSpace(service)
            ? ["restart"]
            : ["restart", service];

        return await DockerComposeService.RunComposeStreamingAsync(workingDirectory, args, cancellationToken: cancellationToken);
    }
}
