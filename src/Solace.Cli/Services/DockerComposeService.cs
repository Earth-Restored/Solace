using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Solace.Cli.Models;
using Spectre.Console;

namespace Solace.Cli.Services;

internal static partial class DockerComposeService
{
    public const string MainComposeFile = "docker-compose.yaml";
    public const string GeneratedComposeFile = "docker-compose.solace.yaml";

    private static readonly HashSet<string> OneShotServices = [with(StringComparer.OrdinalIgnoreCase), "buildplate-server-setup", "db-setup"];

    public static bool IsOneShotService(string serviceName)
        => OneShotServices.Contains(serviceName);

    public static bool IsExpectedCleanExit(DockerComposePsEntry entry)
        => IsOneShotService(entry.Service) &&
           string.Equals(entry.State, "exited", StringComparison.OrdinalIgnoreCase) &&
           (entry.ExitCode is 0 ||
                (entry.ExitCode is null && entry.Status.StartsWith("Exited (0)", StringComparison.OrdinalIgnoreCase)));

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

        var (infoCode, _, infoError) = await RunProcessCaptureAsync("docker", ["info"], Environment.CurrentDirectory, cancellationToken: cancellationToken);
        if (infoCode != 0)
        {
            var hint = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
                ? "Please start [bold]Docker Desktop[/] and wait for it to finish starting."
                : "Make sure the Docker daemon is running (`sudo systemctl start docker`) and your user has permission to access `/var/run/docker.sock`.";

            AnsiConsole.Write(new Panel(
                $"[bold red]Cannot connect to the Docker daemon.[/]\n\n{hint}\n\n[grey]{Markup.Escape(infoError.Trim())}[/]")
            {
                Header = new PanelHeader("[bold yellow] Docker Not Running [/]"),
                Border = BoxBorder.Rounded,
            });
            return false;
        }

        return true;
    }

    public static async Task<int> PullImagesWithRetryAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var exitCode = await RunComposeStreamingAsync(workingDirectory, ["pull"], cancellationToken: cancellationToken);
        if (exitCode is 0)
        {
            return 0;
        }

        AnsiConsole.MarkupLine("[bold yellow]Image pull failed. Retrying with reduced concurrency (COMPOSE_PARALLEL_LIMIT=1)...[/]");

        var retryEnv = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["COMPOSE_PARALLEL_LIMIT"] = "1",
        };

        var (retryCode, sawIPv6Reset) = await RunComposeStreamingAndDetectIPv6ErrorAsync(
            workingDirectory,
            ["--progress", "plain", "pull"],
            extraEnvironment: retryEnv,
            cancellationToken: cancellationToken);

        if (retryCode is not 0 && sawIPv6Reset)
        {
            ShowIPv6PullHintPanel();
        }

        return retryCode;
    }

    public static async Task<bool> AreAnyComposeImagesMissingAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        var (configCode, stdout, _) = await RunComposeCaptureAsync(workingDirectory, ["config", "--images"], cancellationToken: cancellationToken);
        if (configCode is not 0 || string.IsNullOrWhiteSpace(stdout))
        {
            return false;
        }

        var images = stdout
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (images.Count is 0)
        {
            return false;
        }

        List<string> inspectArgs = ["image", "inspect", "--format", "{{.Id}}", .. images];
        var (inspectCode, _, _) = await RunProcessCaptureAsync("docker", inspectArgs, workingDirectory, cancellationToken: cancellationToken);
        return inspectCode is not 0;
    }

    private static async Task<(int ExitCode, bool SawIPv6Reset)> RunComposeStreamingAndDetectIPv6ErrorAsync(
        string workingDirectory,
        IEnumerable<string> composeArgs,
        Dictionary<string, string>? extraEnvironment = null,
        string? extraComposeFile = null,
        CancellationToken cancellationToken = default)
    {
        var args = BuildDockerComposeArguments(workingDirectory, composeArgs, extraComposeFile);
        var startInfo = new ProcessStartInfo("docker")
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in args)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = TryStartProcess(startInfo);
        if (process is null)
        {
            return (-1, false);
        }

        using var cancellationRegistration = cancellationToken.Register(() => TryKillProcessTree(process));

        var sawIPv6Reset = 0;

        async Task PumpAsync(StreamReader reader, TextWriter writer)
        {
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
                if (IsIPv6NetworkErrorLine(line))
                {
                    Volatile.Write(ref sawIPv6Reset, 1);
                }
            }
        }

        var stdoutTask = PumpAsync(process.StandardOutput, Console.Out);
        var stderrTask = PumpAsync(process.StandardError, Console.Error);

        await Task.WhenAll(stdoutTask, stderrTask);
        await process.WaitForExitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        return (process.ExitCode, Volatile.Read(ref sawIPv6Reset) is not 0);
    }

    private static bool IsIPv6NetworkErrorLine(string line)
        => IPv6NetworkErrorRegex().IsMatch(line);

    private static void ShowIPv6PullHintPanel()
    {
        var retryAction = Program.IsInteractiveMenu
            ? "Retry by selecting [bold green]Start Server[/]"
            : "Retry [bold green]solace start[/]";

        string hint;
        if (OperatingSystem.IsLinux())
        {
            hint = $"""
                Docker's image pull was reset over [yellow]IPv6[/].

                [bold]Fix (prefer IPv4 over IPv6):[/]
                1. Edit [cyan]/etc/gai.conf[/] and uncomment or add:
                   [bold white]precedence ::ffff:0:0/96  100[/]
                2. Restart Docker:
                   [bold white]sudo systemctl restart docker[/]
                3. {retryAction}.
                """;
        }
        else
        {
            hint = $"""
                "Docker's image pull was reset over [yellow]IPv6[/].
                
                "[bold]Suggestions:[/]
                "- Disable IPv6 in your network adapter or router, or switch to a network/VPN with working IPv6.
                "- {retryAction} (already-downloaded layers are cached and will resume).
                """;
        }

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(hint)
        {
            Header = new PanelHeader("[bold yellow] IPv6 Connection Reset Detected [/]"),
            Border = BoxBorder.Rounded,
        });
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

    public static async Task<int> RunComposeStreamingWithFooterAsync(
        string workingDirectory,
        IEnumerable<string> composeArgs,
        string footerText,
        Dictionary<string, string>? extraEnvironment = null,
        string? extraComposeFile = null,
        CancellationToken cancellationToken = default)
    {
        if (Console.IsOutputRedirected || Console.IsErrorRedirected)
        {
            return await RunComposeStreamingAsync(workingDirectory, composeArgs, extraEnvironment, extraComposeFile, cancellationToken);
        }

        var supportsAnsi = AnsiConsole.Profile.Capabilities.Ansi;
        var args = BuildDockerComposeArguments(workingDirectory, composeArgs, extraComposeFile, forceAnsi: supportsAnsi);
        return await RunProcessStreamingWithFooterAsync("docker", args, workingDirectory, footerText, supportsAnsi, extraEnvironment, cancellationToken);
    }

    public static async Task<(int ExitCode, string StdOut, string StdError)> RunComposeCaptureAsync(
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
            catch (JsonException)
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
        string? extraComposeFile,
        bool forceAnsi = false)
    {
        var args = new List<string> { "compose" };
        if (forceAnsi)
        {
            args.Add("--ansi");
            args.Add("always");
        }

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
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = TryStartProcess(startInfo);
        if (process is null)
        {
            return -1;
        }

        using var cancellationRegistration = cancellationToken.Register(() => TryKillProcessTree(process));

        await process.WaitForExitAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return process.ExitCode;
    }

    private static async Task<int> RunProcessStreamingWithFooterAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        string footerText,
        bool supportsAnsi,
        Dictionary<string, string>? extraEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                startInfo.Environment[key] = value;
            }
        }

        using var process = TryStartProcess(startInfo);
        if (process is null)
        {
            return -1;
        }

        using var cancellationRegistration = cancellationToken.Register(() => TryKillProcessTree(process));

        var consoleLock = new Lock();
        var footerVisible = false;
        var cursorHidden = false;
        var lastFooterLength = 0;

        void DrawFooterUnlocked()
        {
            var rendered = FormatFooter(footerText, supportsAnsi, out var visibleLength);
            if (supportsAnsi && !cursorHidden)
            {
                Console.Out.Write($"\x1b[?25l{rendered}");
                cursorHidden = true;
            }
            else
            {
                Console.Out.Write(rendered);
            }

            footerVisible = true;
            lastFooterLength = visibleLength;
        }

        void ClearFooterUnlocked()
        {
            var clearSequence = footerVisible
                ? BuildClearFooterSequence(supportsAnsi, lastFooterLength)
                : string.Empty;
            var restoreCursorSequence = cursorHidden ? "\x1b[?25h" : string.Empty;

            if (clearSequence.Length > 0 || restoreCursorSequence.Length > 0)
            {
                Console.Out.Write($"{clearSequence}{restoreCursorSequence}");
            }

            footerVisible = false;
            cursorHidden = false;
            lastFooterLength = 0;
        }

        void WriteLineWithFooter(string line)
        {
            var sanitized = CursorControlSequenceRegex().Replace(line, string.Empty);
            lock (consoleLock)
            {
                var clearPrefix = footerVisible ? BuildClearFooterSequence(supportsAnsi, lastFooterLength) : string.Empty;
                var rendered = FormatFooter(footerText, supportsAnsi, out var visibleLength);
                Console.Out.Write($"{clearPrefix}{sanitized}{Environment.NewLine}{rendered}");
                footerVisible = true;
                lastFooterLength = visibleLength;
            }
        }

        async Task PumpReaderAsync(StreamReader reader, CancellationToken cancellationToken)
        {
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                WriteLineWithFooter(line);
            }
        }

        lock (consoleLock)
        {
            DrawFooterUnlocked();
        }

        try
        {
            var stdoutTask = PumpReaderAsync(process.StandardOutput, cancellationToken);
            var stderrTask = PumpReaderAsync(process.StandardError, cancellationToken);

            await Task.WhenAll(stdoutTask, stderrTask);
            await process.WaitForExitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode;
        }
        finally
        {
            lock (consoleLock)
            {
                ClearFooterUnlocked();
            }
        }
    }

    private static string FormatFooter(string footerText, bool supportsAnsi, out int visibleLength)
    {
        var displayText = supportsAnsi ? $" {footerText} " : $"-- {footerText} --";
        try
        {
            var maxWidth = Console.WindowWidth - 1;
            if (maxWidth > 0)
            {
                displayText = TruncateByRunes(displayText, maxWidth, out visibleLength);
                return supportsAnsi
                    ? $"\x1b[0m\x1b[30;46m{displayText}\x1b[0m"
                    : displayText;
            }
        }
        catch
        {
            // Ignore if console window width is unavailable
        }

        visibleLength = CountRunes(displayText);
        return supportsAnsi
            ? $"\x1b[0m\x1b[30;46m{displayText}\x1b[0m"
            : displayText;
    }

    private static string BuildClearFooterSequence(bool supportsAnsi, int lastFooterLength)
    {
        if (!supportsAnsi)
        {
            return lastFooterLength > 0
                ? $"\r{new string(' ', lastFooterLength)}\r"
                : string.Empty;
        }

        var wrappedRows = 0;
        try
        {
            var currentWidth = Console.WindowWidth;
            if (currentWidth > 0 && lastFooterLength > currentWidth)
            {
                wrappedRows = (lastFooterLength - 1) / currentWidth;
            }
        }
        catch
        {
            // Ignore if console window width is unavailable
        }

        return wrappedRows > 0
            ? $"\r\x1b[2K{string.Concat(Enumerable.Repeat("\x1b[1A\x1b[2K", wrappedRows))}"
            : "\r\x1b[2K";
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race conditions if the process already exited
        }
    }

    private static Process? TryStartProcess(ProcessStartInfo startInfo)
    {
        try
        {
            return Process.Start(startInfo);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or DirectoryNotFoundException or FileNotFoundException)
        {
            Console.Error.WriteLine($"Failed to start '{startInfo.FileName}': {exception.Message}");
            return null;
        }
    }

    private static string TruncateByRunes(string text, int maxRunes, out int runeCount)
    {
        var count = 0;
        var utf16Index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count == maxRunes)
            {
                runeCount = count;
                return text[..utf16Index];
            }

            count++;
            utf16Index += rune.Utf16SequenceLength;
        }

        runeCount = count;
        return text;
    }

    private static int CountRunes(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    [GeneratedRegex(@"\x1b\[[0-9;?]*[ABCDEFGHJKSTf]", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex CursorControlSequenceRegex();

    [GeneratedRegex(@"\[[0-9a-fA-F:]+:[0-9a-fA-F:]+\]:\d+.*(?:connection reset by peer|i/o timeout|unexpected EOF|TLS handshake timeout)", RegexOptions.IgnoreCase | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex IPv6NetworkErrorRegex();

    public static async Task<(int ExitCode, string StdOut, string StdError)> RunProcessCaptureAsync(
        string fileName,
        IEnumerable<string> arguments,
        string workingDirectory,
        Dictionary<string, string>? extraEnvironment = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            if (extraEnvironment is not null)
            {
                foreach (var (key, value) in extraEnvironment)
                {
                    startInfo.Environment[key] = value;
                }
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (-1, "", "Failed to start process.");
            }

            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrorTask = process.StandardError.ReadToEndAsync(cancellationToken);

            await process.WaitForExitAsync(cancellationToken);
            return (process.ExitCode, await stdoutTask, await stderrorTask);
        }
        catch (Exception exception)
        {
            return (-1, "", exception.Message);
        }
    }
}
