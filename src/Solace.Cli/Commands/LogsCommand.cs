using System.CommandLine;
using System.Globalization;
using Solace.Cli.Services;

namespace Solace.Cli.Commands;

internal static class LogsCommand
{
    public static Command CreateCommand()
    {
        var serviceArg = new Argument<string?>("service")
        {
            Description = "Optional service name (e.g. web-portal, caddy)",
            Arity = ArgumentArity.ZeroOrOne,
        };

        var allOption = new Option<bool>("--all", "-a")
        {
            Description = "Show all logs instead of only the last N lines",
        };

        var tailOption = new Option<int>("--tail", "-n")
        {
            Description = "Number of recent log lines to show (ignored when --all is set)",
            DefaultValueFactory = _ => 100,
        };

        var noFollowOption = new Option<bool>("--no-follow")
        {
            Description = "Print logs and exit instead of following",
        };

        var command = new Command("logs", "View container logs")
        {
            serviceArg,
            allOption,
            tailOption,
            noFollowOption,
        };

        command.SetAction(async (parseResult, cancellationToken) =>
            await RunAsync(
                Environment.CurrentDirectory,
                parseResult.GetValue(serviceArg),
                showAll: parseResult.GetValue(allOption),
                tailLines: parseResult.GetValue(tailOption),
                follow: !parseResult.GetValue(noFollowOption),
                cancellationToken));

        return command;
    }

    public static async Task<int> RunAsync(
        string workingDirectory,
        string? service,
        bool showAll = false,
        int tailLines = 100,
        bool follow = true,
        CancellationToken cancellationToken = default)
    {
        if (!await DockerComposeService.EnsureDockerReadyAsync(cancellationToken))
        {
            return 1;
        }

        List<string> args = ["logs"];
        if (follow)
        {
            args.Add("-f");
        }

        if (!showAll)
        {
            args.Add("--tail");
            args.Add(tailLines.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(service))
        {
            args.Add(service);
        }

        if (follow)
        {
            return await DockerComposeService.RunComposeStreamingWithFooterAsync(
                workingDirectory,
                args,
                "Following logs - Press Ctrl+C to stop",
                cancellationToken: cancellationToken);
        }

        return await DockerComposeService.RunComposeStreamingAsync(workingDirectory, args, cancellationToken: cancellationToken);
    }
}
