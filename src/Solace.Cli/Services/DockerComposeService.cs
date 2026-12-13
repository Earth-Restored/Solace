using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Solace.Cli.Models;
using Spectre.Console;

namespace Solace.Cli.Services;

internal static class DockerComposeService
{
    public const string MainComposeFile = "docker-compose.yaml";
    public const string GeneratedComposeFile = "docker-compose.solace.yaml";

    public static List<string> GetComposeFiles(string workingDirectory, string? extraComposeFile = null)
    {
        var files = new List<string>();

        var mainYaml = Path.Combine(workingDirectory, MainComposeFile);
        var mainYml = Path.Combine(workingDirectory, "docker-compose.yml");
        if (File.Exists(mainYaml))
        {
            files.Add(MainComposeFile);
        }
        else if (File.Exists(mainYml))
        {
            files.Add("docker-compose.yml");
        }

        if (File.Exists(Path.Combine(workingDirectory, GeneratedComposeFile)))
        {
            files.Add(GeneratedComposeFile);
        }

        if (File.Exists(Path.Combine(workingDirectory, "docker-compose.override.yaml")))
        {
            files.Add("docker-compose.override.yaml");
        }
        else if (File.Exists(Path.Combine(workingDirectory, "docker-compose.override.yml")))
        {
            files.Add("docker-compose.override.yml");
        }

        if (!string.IsNullOrWhiteSpace(extraComposeFile))
        {
            files.Add(extraComposeFile);
        }

        return files;
    }

    public static async Task<bool> EnsureDockerReadyAsync(CancellationToken cancellationToken = default)
    {
        var (dockerCode, _, _) = await RunProcessCaptureAsync("docker", ["--version"], Environment.CurrentDirectory, cancellationToken: cancellationToken);
        if (dockerCode != 0)
        {
            AnsiConsole.Write(new Panel(
                "[bold red]Docker is not installed or not in your PATH.[/]\n\n" +
                "Please install Docker Desktop (Windows/macOS) or Docker Engine (Linux):\n" +
                "[link]https://www.docker.com/products/docker-desktop/[/]")
            {
                Header = new PanelHeader("[bold red] Docker Required [/]"),
                Border = BoxBorder.Rounded,
            });
            return false;
        }

        var (composeCode, _, _) = await RunProcessCaptureAsync("docker", ["compose", "version"], Environment.CurrentDirectory, cancellationToken: cancellationToken);
        if (composeCode != 0)
        {
            AnsiConsole.MarkupLine("[bold red]Error:[/] Docker Compose v2 plugin (`docker compose`) is not available.");
            return false;
        }

        var (infoCode, _, infoErr) = await RunProcessCaptureAsync("docker", ["info"], Environment.CurrentDirectory, cancellationToken: cancellationToken);
        if (infoCode != 0)
        {
            var hint = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? "Please start [bold]Docker Desktop[/] and wait for it to finish starting."
                : "Make sure the Docker daemon is running (`sudo systemctl start docker`) and your user has permission to access `/var/run/docker.sock`.";

            AnsiConsole.Write(new Panel(
                $"[bold red]Cannot connect to the Docker daemon.[/]\n\n{hint}\n\n[grey]{Markup.Escape(infoErr.Trim())}[/]")
            {
                Header = new PanelHeader("[bold yellow] Docker Not Running [/]"),
                Border = BoxBorder.Rounded,
            });
            return false;
        }

        return true;
    }

    public static async Task<int> RunComposeStreamingAsync(
        string workingDirectory,
        IEnumerable<string> composeArgs,
        Dictionary<string, string>? extraEnvironment = null,
        string? extraComposeFile = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildDockerComposeArguments(workingDirectory, composeArgs, extraComposeFile);
        return await RunProcessStreamingAsync("docker", args, workingDirectory, extraEnvironment, cancellationToken);
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunComposeCaptureAsync(
        string workingDirectory,
        IEnumerable<string> composeArgs,
        Dictionary<string, string>? extraEnvironment = null,
        string? extraComposeFile = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildDockerComposeArguments(workingDirectory, composeArgs, extraComposeFile);
        return await RunProcessCaptureAsync("docker", args, workingDirectory, extraEnvironment, cancellationToken);
    }

    public static async Task<List<DockerComposePsEntry>> GetPsAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var (exitCode, stdout, _) = await RunComposeCaptureAsync(workingDirectory, ["ps", "--all", "--format", "json"], cancellationToken: cancellationToken);
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
        {
            return [];
        }

        var trimmed = stdout.Trim();
        if (trimmed.StartsWith('['))
        {
            return JsonSerializer.Deserialize(trimmed, CliJsonContext.Default.ListDockerComposePsEntry) ?? [];
        }

        var entries = new List<DockerComposePsEntry>();
        using var reader = new StringReader(trimmed);
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                var item = JsonSerializer.Deserialize(line, CliJsonContext.Default.DockerComposePsEntry);
                if (item is not null)
                {
                    entries.Add(item);
                }
            }
            catch
            {
                // Ignore malformed lines
            }
        }

        return entries;
    }

    public static async Task<bool> IsStackRunningAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var entries = await GetPsAsync(workingDirectory, cancellationToken);
        return entries.Any(e => string.Equals(e.State, "running", StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> BuildDockerComposeArguments(
        string workingDirectory,
        IEnumerable<string> composeArgs,
        string? extraComposeFile)
    {
        var args = new List<string> { "compose" };
        foreach (var file in GetComposeFiles(workingDirectory, extraComposeFile))
        {
            args.Add("-f");
            args.Add(file);
        }

        args.AddRange(composeArgs);
        return args;
    }

    public static async Task<int> RunProcessStreamingAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        Dictionary<string, string>? extraEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        foreach (var arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                psi.Environment[key] = value;
            }
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return -1;
        }

        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    public static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessCaptureAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        Dictionary<string, string>? extraEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            if (extraEnvironment is not null)
            {
                foreach (var (key, value) in extraEnvironment)
                {
                    psi.Environment[key] = value;
                }
            }

            using var process = Process.Start(psi);
            if (process is null)
            {
                return (-1, "", "Failed to start process.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await stdoutTask, await stderrTask);
        }
        catch (Exception exception)
        {
            return (-1, "", exception.Message);
        }
    }
}
