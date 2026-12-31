using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Solace.Cli.Models;
using Spectre.Console;

namespace Solace.Cli.Services;

internal static partial class SystemdService
{
    public const string DefaultServiceName = "solace";
    public const string DefaultUpdateSchedule = "*-*-* 04:00:00";
    public const string DefaultUpdateRandomizedDelay = "15m";
    public const string SystemdExecEnvVar = "SOLACE_SYSTEMD_EXEC";
    public const string ServiceNameEnvKey = "SOLACE_SYSTEMD_SERVICE";

    public static bool IsRunningUnderSystemd()
        => string.Equals(Environment.GetEnvironmentVariable(SystemdExecEnvVar), "1", StringComparison.Ordinal);

    public static bool IsSystemdAvailable()
        => OperatingSystem.IsLinux() && Directory.Exists("/run/systemd/system");

    public static bool IsRoot()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        try
        {
            foreach (var line in File.ReadLines("/proc/self/status"))
            {
                if (line.StartsWith("Uid:", StringComparison.Ordinal))
                {
                    var parts = line.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                    // format: Uid: <real> <effective> <saved> <fs>
                    if (parts.Length >= 3)
                    {
                        return string.Equals(parts[2], "0", StringComparison.Ordinal);
                    }

                    break;
                }
            }
        }
        catch
        {
        }

        return string.Equals(Environment.UserName, "root", StringComparison.Ordinal);
    }

    public static string NormalizeServiceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return DefaultServiceName;
        }

        var trimmed = name.Trim();
        if (trimmed.EndsWith(".service", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^".service".Length];
        }

        return trimmed;
    }

    public static bool IsValidServiceName(string serviceName)
        => !string.IsNullOrWhiteSpace(serviceName) &&
           !serviceName.Contains("..", StringComparison.Ordinal) &&
           ValidServiceNameRegex().IsMatch(serviceName);

    public static string GetUnitFilePath(SystemdScope scope, string serviceName)
        => GetUnitFilePathCore(scope, $"{serviceName}.service");

    public static string GetUpdateServiceUnitName(string serviceName)
        => $"{serviceName}-update.service";

    public static string GetUpdateTimerUnitName(string serviceName)
        => $"{serviceName}-update.timer";

    public static string GetUpdateServiceUnitFilePath(SystemdScope scope, string serviceName)
        => GetUnitFilePathCore(scope, GetUpdateServiceUnitName(serviceName));

    public static string GetUpdateTimerUnitFilePath(SystemdScope scope, string serviceName)
        => GetUnitFilePathCore(scope, GetUpdateTimerUnitName(serviceName));

    public static string NormalizeUpdateSchedule(string? schedule)
    {
        if (string.IsNullOrWhiteSpace(schedule))
        {
            return DefaultUpdateSchedule;
        }

        var trimmed = schedule.Trim();
        var timeMatch = TimeOnlyRegex().Match(trimmed);
        if (timeMatch.Success &&
            int.TryParse(timeMatch.Groups["hour"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var hour) &&
            int.TryParse(timeMatch.Groups["minute"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minute) &&
            hour is >= 0 and <= 23 &&
            minute is >= 0 and <= 59)
        {
            var second = 0;
            if (timeMatch.Groups["second"].Success &&
                (!int.TryParse(timeMatch.Groups["second"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out second) ||
                 second is < 0 or > 59))
            {
                return trimmed;
            }

            return string.Create(CultureInfo.InvariantCulture, $"*-*-* {hour:D2}:{minute:D2}:{second:D2}");
        }

        return trimmed;
    }

    public static bool IsValidUpdateSchedule(string schedule)
        => !string.IsNullOrWhiteSpace(schedule) &&
           !schedule.Contains('\r', StringComparison.Ordinal) &&
           !schedule.Contains('\n', StringComparison.Ordinal);

    private static string GetUnitFilePathCore(SystemdScope scope, string fileName)
    {
        if (scope is SystemdScope.System)
        {
            return Path.Combine("/etc/systemd/system", fileName);
        }

        var xdgConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        var configRoot = !string.IsNullOrWhiteSpace(xdgConfigHome)
            ? xdgConfigHome
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");

        return Path.Combine(configRoot, "systemd", "user", fileName);
    }

    public static async Task<string?> GetDefaultRunAsUserAsync(string? workingDirectory = null, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var directoryOwner = await TryGetDirectoryOwnerAsync(workingDirectory, cancellationToken);
        if (!string.IsNullOrWhiteSpace(directoryOwner) && !string.Equals(directoryOwner, "root", StringComparison.Ordinal))
        {
            return directoryOwner;
        }

        var sudoUser = Environment.GetEnvironmentVariable("SUDO_USER");
        if (!string.IsNullOrWhiteSpace(sudoUser) && !string.Equals(sudoUser, "root", StringComparison.Ordinal))
        {
            return sudoUser;
        }

        if (!IsRoot() && !string.IsNullOrWhiteSpace(Environment.UserName))
        {
            return Environment.UserName;
        }

        return null;
    }

    private static async Task<string?> TryGetDirectoryOwnerAsync(string? workingDirectory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return null;
        }

        try
        {
            var fullPath = Path.GetFullPath(workingDirectory);
            if (!Directory.Exists(fullPath))
            {
                return null;
            }

            var (exitCode, stdout, _) = await DockerComposeService.RunProcessCaptureAsync(
                "stat",
                ["-c", "%U", fullPath],
                Environment.CurrentDirectory,
                cancellationToken: cancellationToken);

            if (exitCode is 0)
            {
                var owner = stdout.Trim();
                if (!string.IsNullOrWhiteSpace(owner) && !string.Equals(owner, "UNKNOWN", StringComparison.Ordinal))
                {
                    return owner;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    public static async Task<SystemdUnitInfo?> GetManagedUnitAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        if (!IsSystemdAvailable() || IsRunningUnderSystemd())
        {
            return null;
        }

        return await FindInstalledUnitAsync(workingDirectory, cancellationToken);
    }

    public static async Task<SystemdUnitInfo?> FindInstalledUnitAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return null;
        }

        var fullWorkingDir = TrimTrailingSeparator(Path.GetFullPath(workingDirectory));
        var candidateNames = new List<string>();

        var envPath = Path.Combine(workingDirectory, ".env");
        if (File.Exists(envPath))
        {
            var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);
            var configuredName = env.GetOrDefault(ServiceNameEnvKey);
            if (!string.IsNullOrWhiteSpace(configuredName))
            {
                var normalized = NormalizeServiceName(configuredName);
                if (IsValidServiceName(normalized))
                {
                    candidateNames.Add(normalized);
                }
            }
        }

        if (!candidateNames.Contains(DefaultServiceName, StringComparer.Ordinal))
        {
            candidateNames.Add(DefaultServiceName);
        }

        foreach (var serviceName in candidateNames)
        {
            foreach (var scope in new[] { SystemdScope.User, SystemdScope.System })
            {
                var unitPath = GetUnitFilePath(scope, serviceName);
                if (!File.Exists(unitPath))
                {
                    continue;
                }

                var unitWorkingDir = await TryReadWorkingDirectoryAsync(unitPath, cancellationToken);
                if (unitWorkingDir is null ||
                    string.Equals(TrimTrailingSeparator(Path.GetFullPath(unitWorkingDir)), fullWorkingDir, StringComparison.Ordinal))
                {
                    return new SystemdUnitInfo(serviceName, scope, unitPath, unitWorkingDir);
                }
            }
        }

        return null;
    }

    public static string GenerateUnitFile(string workingDirectory, SystemdScope scope, string serviceName, string? executablePath = null, string? runAsUser = null)
    {
        var fullWorkingDir = Path.GetFullPath(workingDirectory);
        var resolvedExe = !string.IsNullOrWhiteSpace(executablePath)
            ? Path.GetFullPath(executablePath)
            : InstallDirectory.GetResolvedExecutablePath() ?? Path.Combine(fullWorkingDir, "solace");

        var quotedExe = QuoteSystemdExecArg(resolvedExe);
        var description = string.Equals(serviceName, DefaultServiceName, StringComparison.Ordinal)
            ? "Solace Server"
            : $"Solace Server ({serviceName})";

        var builder = new StringBuilder();
        builder.AppendLine("[Unit]");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Description={description}");

        if (scope is SystemdScope.System)
        {
            builder.AppendLine("After=docker.service network-online.target");
            builder.AppendLine("Requires=docker.service");
            builder.AppendLine("Wants=network-online.target");
        }
        else
        {
            builder.AppendLine("After=network-online.target");
            builder.AppendLine("Wants=network-online.target");
        }

        builder.AppendLine();
        builder.AppendLine("[Service]");
        builder.AppendLine("Type=oneshot");
        builder.AppendLine("RemainAfterExit=yes");

        if (scope is SystemdScope.System && !string.IsNullOrWhiteSpace(runAsUser) && !string.Equals(runAsUser, "root", StringComparison.Ordinal))
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"User={runAsUser}");
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"WorkingDirectory={fullWorkingDir}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Environment={SystemdExecEnvVar}=1");
        builder.AppendLine("Environment=SOLACE_NO_UPDATE_CHECK=1");
        builder.AppendLine(CultureInfo.InvariantCulture, $"ExecStart={quotedExe} start --no-wait");
        builder.AppendLine(CultureInfo.InvariantCulture, $"ExecStop={quotedExe} stop");
        builder.AppendLine("TimeoutStartSec=600");
        builder.AppendLine("TimeoutStopSec=120");
        builder.AppendLine();
        builder.AppendLine("[Install]");
        builder.AppendLine(scope is SystemdScope.System ? "WantedBy=multi-user.target" : "WantedBy=default.target");

        return builder.ToString();
    }

    public static string GenerateUpdateServiceUnitFile(string workingDirectory, SystemdScope scope, string serviceName, string? executablePath = null, string? runAsUser = null)
    {
        var fullWorkingDir = Path.GetFullPath(workingDirectory);
        var resolvedExe = !string.IsNullOrWhiteSpace(executablePath)
            ? Path.GetFullPath(executablePath)
            : InstallDirectory.GetResolvedExecutablePath() ?? Path.Combine(fullWorkingDir, "solace");

        var quotedExe = QuoteSystemdExecArg(resolvedExe);
        var description = string.Equals(serviceName, DefaultServiceName, StringComparison.Ordinal)
            ? "Solace Server Auto-Update"
            : $"Solace Server Auto-Update ({serviceName})";

        var builder = new StringBuilder();
        builder.AppendLine("[Unit]");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Description={description}");

        if (scope is SystemdScope.System)
        {
            builder.AppendLine("After=docker.service network-online.target");
            builder.AppendLine("Requires=docker.service");
            builder.AppendLine("Wants=network-online.target");
        }
        else
        {
            builder.AppendLine("After=network-online.target");
            builder.AppendLine("Wants=network-online.target");
        }

        builder.AppendLine();
        builder.AppendLine("[Service]");
        builder.AppendLine("Type=oneshot");

        if (scope is SystemdScope.System && !string.IsNullOrWhiteSpace(runAsUser) && !string.Equals(runAsUser, "root", StringComparison.Ordinal))
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"User={runAsUser}");
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"WorkingDirectory={fullWorkingDir}");
        builder.AppendLine("Environment=SOLACE_NO_UPDATE_CHECK=1");
        builder.AppendLine(CultureInfo.InvariantCulture, $"ExecStart={quotedExe} update --yes --update-mode only-if-newer");
        builder.AppendLine("TimeoutStartSec=900");

        return builder.ToString();
    }

    public static string GenerateUpdateTimerUnitFile(string serviceName, string? updateSchedule = null)
    {
        var description = string.Equals(serviceName, DefaultServiceName, StringComparison.Ordinal)
            ? "Periodic Solace Server Auto-Update"
            : $"Periodic Solace Server Auto-Update ({serviceName})";

        var normalizedSchedule = NormalizeUpdateSchedule(updateSchedule);

        var builder = new StringBuilder();
        builder.AppendLine("[Unit]");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Description={description}");
        builder.AppendLine();
        builder.AppendLine("[Timer]");
        builder.AppendLine(CultureInfo.InvariantCulture, $"OnCalendar={normalizedSchedule}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"RandomizedDelaySec={DefaultUpdateRandomizedDelay}");
        builder.AppendLine("Persistent=true");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Unit={GetUpdateServiceUnitName(serviceName)}");
        builder.AppendLine();
        builder.AppendLine("[Install]");
        builder.AppendLine("WantedBy=timers.target");

        return builder.ToString();
    }

    public static async Task<int> InstallAsync(string workingDirectory, SystemdScope scope, string serviceName, bool enable, string? runAsUser, bool autoUpdate = false, string? updateSchedule = null, CancellationToken cancellationToken = default)
    {
        if (!IsSystemdAvailable())
        {
            AnsiConsole.MarkupLine("[bold red]Error:[/] systemd does not appear to be running on this system.");
            return 1;
        }

        if (!IsValidServiceName(serviceName))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Invalid systemd service name: [yellow]{Markup.Escape(serviceName)}[/]");
            return 1;
        }

        var normalizedSchedule = NormalizeUpdateSchedule(updateSchedule);
        if (autoUpdate && !IsValidUpdateSchedule(normalizedSchedule))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Invalid update schedule: [yellow]{Markup.Escape(updateSchedule ?? string.Empty)}[/]");
            return 1;
        }

        var effectiveRunAsUser = scope is SystemdScope.System
            ? (string.IsNullOrWhiteSpace(runAsUser) ? await GetDefaultRunAsUserAsync(workingDirectory, cancellationToken) : runAsUser.Trim())
            : null;

        var unitPath = GetUnitFilePath(scope, serviceName);
        var unitContent = GenerateUnitFile(workingDirectory, scope, serviceName, runAsUser: effectiveRunAsUser);

        var writeCode = await WriteUnitFileAsync(workingDirectory, scope, serviceName, effectiveRunAsUser, unitPath, unitContent, ".service", cancellationToken);
        if (writeCode is not 0)
        {
            return writeCode;
        }

        var updateServiceName = GetUpdateServiceUnitName(serviceName);
        var updateTimerName = GetUpdateTimerUnitName(serviceName);
        var updateServicePath = GetUpdateServiceUnitFilePath(scope, serviceName);
        var updateTimerPath = GetUpdateTimerUnitFilePath(scope, serviceName);

        if (autoUpdate)
        {
            var updateServiceContent = GenerateUpdateServiceUnitFile(workingDirectory, scope, serviceName, runAsUser: effectiveRunAsUser);
            var updateTimerContent = GenerateUpdateTimerUnitFile(serviceName, normalizedSchedule);

            writeCode = await WriteUnitFileAsync(workingDirectory, scope, serviceName, effectiveRunAsUser, updateServicePath, updateServiceContent, "-update.service", cancellationToken);
            if (writeCode is not 0)
            {
                return writeCode;
            }

            writeCode = await WriteUnitFileAsync(workingDirectory, scope, serviceName, effectiveRunAsUser, updateTimerPath, updateTimerContent, "-update.timer", cancellationToken);
            if (writeCode is not 0)
            {
                return writeCode;
            }
        }
        else
        {
            await RemoveUpdateUnitsIfPresentAsync(workingDirectory, scope, serviceName, reloadDaemon: false, cancellationToken);
        }

        var reloadCode = await RunSystemctlAsync(scope, ["daemon-reload"], workingDirectory, requiresWrite: true, cancellationToken);
        if (reloadCode is not 0)
        {
            AnsiConsole.MarkupLine("[bold red]Failed to reload systemd daemon.[/]");
            return reloadCode;
        }

        if (enable)
        {
            var enableCode = await RunSystemctlAsync(scope, ["enable", $"{serviceName}.service"], workingDirectory, requiresWrite: true, cancellationToken);
            if (enableCode is not 0)
            {
                AnsiConsole.MarkupLine($"[bold yellow]Warning:[/] Unit file was installed, but enabling {Markup.Escape(serviceName)}.service failed.");
            }
        }

        if (autoUpdate)
        {
            var timerEnableCode = await RunSystemctlAsync(scope, ["enable", "--now", updateTimerName], workingDirectory, requiresWrite: true, cancellationToken);
            if (timerEnableCode is not 0)
            {
                AnsiConsole.MarkupLine($"[bold yellow]Warning:[/] Update timer was installed, but enabling {Markup.Escape(updateTimerName)} failed.");
            }
        }

        if (scope is SystemdScope.User && (enable || autoUpdate) && !string.IsNullOrWhiteSpace(Environment.UserName))
        {
            var (lingerCode, _, _) = await DockerComposeService.RunProcessCaptureAsync(
                "loginctl",
                ["enable-linger", Environment.UserName],
                workingDirectory,
                cancellationToken: cancellationToken);

            if (lingerCode is not 0)
            {
                AnsiConsole.MarkupLine(
                    $"""
                    [yellow]Note:[/] Could not enable user lingering automatically. To start Solace on boot without logging in, run:
                      [bold white]sudo loginctl enable-linger {Markup.Escape(Environment.UserName)}[/]
                    """);
            }
        }

        await SaveServiceNameToEnvIfCustomAsync(workingDirectory, serviceName, cancellationToken);

        var ctlPrefix = scope is SystemdScope.User ? "systemctl --user" : "sudo systemctl";
        var autoUpdateSummary = autoUpdate
            ? $"enabled ({normalizedSchedule}, +{DefaultUpdateRandomizedDelay} jitter)"
            : "disabled";
        var updateJournalHint = autoUpdate
            ? $"\n  [white]{ctlPrefix} status {Markup.Escape(updateTimerName)}[/]\n  [white]{(scope is SystemdScope.User ? "journalctl --user" : "journalctl")} -u {Markup.Escape(updateServiceName)} -e[/]"
            : string.Empty;

        AnsiConsole.Write(new Panel(
            $"""
            [bold green]Unit file:[/]   {Markup.Escape(unitPath)}
            [bold green]Scope:[/]       {(scope is SystemdScope.User ? "user" : "system")}
            {(effectiveRunAsUser is not null ? $"[bold green]Run as:[/]      {Markup.Escape(effectiveRunAsUser)}\n" : string.Empty)}
            [bold green]Auto-start:[/]  {(enable ? "enabled" : "disabled")}
            [bold green]Auto-update:[/] {Markup.Escape(autoUpdateSummary)}
            
            [grey]You can manage Solace with either [white]solace start/stop/restart/status[/] or:
              [white]{ctlPrefix} start {Markup.Escape(serviceName)}[/]
              [white]{ctlPrefix} stop {Markup.Escape(serviceName)}[/]
              [white]{ctlPrefix} status {Markup.Escape(serviceName)}[/]{updateJournalHint}[/]
            """)
        {
            Header = new PanelHeader("[bold green] Systemd Service Installed [/]"),
            Border = BoxBorder.Rounded,
        });

        return 0;
    }

    private static async Task<int> WriteUnitFileAsync(string workingDirectory, SystemdScope scope, string serviceName, string? effectiveRunAsUser, string unitPath, string unitContent, string tempSuffix, CancellationToken cancellationToken)
    {
        if (scope is SystemdScope.User || IsRoot())
        {
            var unitDir = Path.GetDirectoryName(unitPath);
            if (!string.IsNullOrEmpty(unitDir))
            {
                Directory.CreateDirectory(unitDir);
            }

            await File.WriteAllTextAsync(unitPath, unitContent, new UTF8Encoding(false), cancellationToken);
            return 0;
        }

        var tempPath = Path.Combine(Path.GetTempPath(), $"solace-{Guid.NewGuid():N}{tempSuffix}");

        try
        {
            await File.WriteAllTextAsync(tempPath, unitContent, new UTF8Encoding(false), cancellationToken);
            AnsiConsole.MarkupLine($"[cyan]Installing unit file to {Markup.Escape(unitPath)} (requires sudo)...[/]");
            var installCode = await DockerComposeService.RunProcessStreamingAsync(
                "sudo",
                ["install", "-D", "-m", "0644", tempPath, unitPath],
                workingDirectory,
                cancellationToken: cancellationToken);

            if (installCode is not 0)
            {
                AnsiConsole.MarkupLine("[bold red]Failed to install systemd unit file.[/]");
                var runAsHint = !string.IsNullOrWhiteSpace(effectiveRunAsUser)
                    ? $" --run-as {Markup.Escape(effectiveRunAsUser)}"
                    : string.Empty;
                var nameHint = !string.Equals(serviceName, DefaultServiceName, StringComparison.Ordinal)
                    ? $" --name {Markup.Escape(serviceName)}"
                    : string.Empty;
                var resolvedExe = InstallDirectory.GetResolvedExecutablePath() ?? Path.Combine(Path.GetFullPath(workingDirectory), "solace");
                AnsiConsole.MarkupLine(
                    $"""
                    [yellow]Hint:[/] Installing a system service requires root/sudo privileges. You can either:
                      1. Install a user service (no sudo required):
                         [bold white]{Markup.Escape(resolvedExe)} service install --user{nameHint}[/]
                      2. Run the install from a sudo-enabled or root account:
                         [bold white]sudo {Markup.Escape(resolvedExe)} service install{nameHint}{runAsHint}[/]
                    """);
                return installCode;
            }

            return 0;
        }
        finally
        {
            TryDeleteFile(tempPath);
        }
    }

    private static async Task<int> RemoveUnitFileAsync(string workingDirectory, SystemdScope scope, string unitPath, CancellationToken cancellationToken)
    {
        if (!File.Exists(unitPath))
        {
            return 0;
        }

        if (scope is SystemdScope.User || IsRoot())
        {
            File.Delete(unitPath);
            return 0;
        }

        var rmCode = await DockerComposeService.RunProcessStreamingAsync(
            "sudo",
            ["rm", "-f", unitPath],
            workingDirectory,
            cancellationToken: cancellationToken);

        if (rmCode is not 0)
        {
            AnsiConsole.MarkupLine($"[bold red]Failed to remove {Markup.Escape(unitPath)}.[/]");
            return rmCode;
        }

        return 0;
    }

    private static async Task RemoveUpdateUnitsIfPresentAsync(string workingDirectory, SystemdScope scope, string serviceName, bool reloadDaemon, CancellationToken cancellationToken)
    {
        var updateServiceName = GetUpdateServiceUnitName(serviceName);
        var updateTimerName = GetUpdateTimerUnitName(serviceName);
        var updateServicePath = GetUpdateServiceUnitFilePath(scope, serviceName);
        var updateTimerPath = GetUpdateTimerUnitFilePath(scope, serviceName);

        var removedAny = false;

        if (File.Exists(updateTimerPath))
        {
            await RunSystemctlAsync(scope, ["stop", updateTimerName], workingDirectory, requiresWrite: true, cancellationToken);
            await RunSystemctlAsync(scope, ["disable", updateTimerName], workingDirectory, requiresWrite: true, cancellationToken);
            if (await RemoveUnitFileAsync(workingDirectory, scope, updateTimerPath, cancellationToken) is 0)
            {
                removedAny = true;
            }
        }

        if (File.Exists(updateServicePath))
        {
            await RunSystemctlAsync(scope, ["stop", updateServiceName], workingDirectory, requiresWrite: true, cancellationToken);
            if (await RemoveUnitFileAsync(workingDirectory, scope, updateServicePath, cancellationToken) is 0)
            {
                removedAny = true;
            }
        }

        if (reloadDaemon && removedAny)
        {
            await RunSystemctlAsync(scope, ["daemon-reload"], workingDirectory, requiresWrite: true, cancellationToken);
        }
    }

    public static async Task<int> UninstallAsync(string workingDirectory, SystemdScope scope, string serviceName, CancellationToken cancellationToken = default)
    {
        if (!IsSystemdAvailable())
        {
            AnsiConsole.MarkupLine("[bold red]Error:[/] systemd does not appear to be running on this system.");
            return 1;
        }

        if (!IsValidServiceName(serviceName))
        {
            AnsiConsole.MarkupLine($"[bold red]Error:[/] Invalid systemd service name: [yellow]{Markup.Escape(serviceName)}[/]");
            return 1;
        }

        var unitPath = GetUnitFilePath(scope, serviceName);
        if (!File.Exists(unitPath))
        {
            AnsiConsole.MarkupLine($"[yellow]Systemd unit not found at {Markup.Escape(unitPath)}.[/]");
            return 1;
        }

        var unitName = $"{serviceName}.service";
        var status = await GetUnitStatusAsync(new SystemdUnitInfo(serviceName, scope, unitPath, workingDirectory), cancellationToken);
        if (status.IsActive)
        {
            AnsiConsole.MarkupLine($"[cyan]Stopping {Markup.Escape(unitName)}...[/]");
            await RunSystemctlAsync(scope, ["stop", unitName], workingDirectory, requiresWrite: true, cancellationToken);
        }

        await RunSystemctlAsync(scope, ["disable", unitName], workingDirectory, requiresWrite: true, cancellationToken);

        var rmCode = await RemoveUnitFileAsync(workingDirectory, scope, unitPath, cancellationToken);
        if (rmCode is not 0)
        {
            return rmCode;
        }

        await RemoveUpdateUnitsIfPresentAsync(workingDirectory, scope, serviceName, reloadDaemon: false, cancellationToken);

        await RunSystemctlAsync(scope, ["daemon-reload"], workingDirectory, requiresWrite: true, cancellationToken);
        await ClearServiceNameFromEnvIfMatchesAsync(workingDirectory, serviceName, cancellationToken);

        AnsiConsole.MarkupLine($"[bold green]Removed systemd service {Markup.Escape(unitName)}.[/]");
        return 0;
    }

    public static async Task<SystemdTimerStatus?> GetUpdateTimerStatusAsync(SystemdUnitInfo unit, CancellationToken cancellationToken = default)
    {
        var timerPath = GetUpdateTimerUnitFilePath(unit.Scope, unit.ServiceName);
        if (!File.Exists(timerPath))
        {
            return null;
        }

        var timerUnitName = GetUpdateTimerUnitName(unit.ServiceName);
        var (_, showOut, _) = await RunSystemctlCaptureAsync(
            unit.Scope,
            ["show", timerUnitName, "--property=ActiveState,UnitFileState,NextElapseUSecRealtime", "--no-pager"],
            cancellationToken);

        var activeState = "unknown";
        var unitFileState = "unknown";
        string? nextElapse = null;

        foreach (var rawLine in showOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var sepIndex = rawLine.IndexOf('=');
            if (sepIndex <= 0)
            {
                continue;
            }

            var key = rawLine[..sepIndex].Trim();
            var value = rawLine[(sepIndex + 1)..].Trim();
            switch (key)
            {
                case "ActiveState" when !string.IsNullOrWhiteSpace(value):
                    activeState = value;
                    break;
                case "UnitFileState" when !string.IsNullOrWhiteSpace(value):
                    unitFileState = value;
                    break;
                case "NextElapseUSecRealtime" when !string.IsNullOrWhiteSpace(value):
                    nextElapse = value;
                    break;
            }
        }

        var schedule = await TryReadUnitValueAsync(timerPath, "OnCalendar=", cancellationToken);

        return new SystemdTimerStatus(timerUnitName, activeState, unitFileState, nextElapse, schedule);
    }

    public static async Task<SystemdUnitStatus> GetUnitStatusAsync(SystemdUnitInfo unit, CancellationToken cancellationToken = default)
    {
        var unitName = $"{unit.ServiceName}.service";
        var (_, activeOut, _) = await RunSystemctlCaptureAsync(unit.Scope, ["is-active", unitName], cancellationToken);
        var (_, enabledOut, _) = await RunSystemctlCaptureAsync(unit.Scope, ["is-enabled", unitName], cancellationToken);

        var activeState = string.IsNullOrWhiteSpace(activeOut) ? "unknown" : activeOut.Trim();
        var enabledState = string.IsNullOrWhiteSpace(enabledOut) ? "unknown" : enabledOut.Trim();

        return new SystemdUnitStatus(unit, activeState, enabledState);
    }

    public static async Task<int> StartUnitAsync(SystemdUnitInfo unit, string workingDirectory, CancellationToken cancellationToken = default)
        => await RunSystemctlAsync(unit.Scope, ["start", $"{unit.ServiceName}.service"], workingDirectory, requiresWrite: true, cancellationToken);

    public static async Task<int> StopUnitAsync(SystemdUnitInfo unit, string workingDirectory, CancellationToken cancellationToken = default)
        => await RunSystemctlAsync(unit.Scope, ["stop", $"{unit.ServiceName}.service"], workingDirectory, requiresWrite: true, cancellationToken);

    public static async Task<int> RestartUnitAsync(SystemdUnitInfo unit, string workingDirectory, CancellationToken cancellationToken = default)
        => await RunSystemctlAsync(unit.Scope, ["restart", $"{unit.ServiceName}.service"], workingDirectory, requiresWrite: true, cancellationToken);

    public static string GetJournalHint(SystemdUnitInfo unit)
    {
        var prefix = unit.Scope is SystemdScope.User ? "journalctl --user" : "journalctl";
        return $"{prefix} -u {unit.ServiceName}.service -e";
    }

    private static async Task<int> RunSystemctlAsync(SystemdScope scope, IEnumerable<string> args, string workingDirectory, bool requiresWrite, CancellationToken cancellationToken)
    {
        var fullArgs = new List<string>();
        string command;

        if (scope is SystemdScope.System && requiresWrite && !IsRoot())
        {
            command = "sudo";
            fullArgs.Add("systemctl");
        }
        else
        {
            command = "systemctl";
        }

        if (scope is SystemdScope.User)
        {
            fullArgs.Add("--user");
        }

        fullArgs.AddRange(args);
        return await DockerComposeService.RunProcessStreamingAsync(command, fullArgs, workingDirectory, cancellationToken: cancellationToken);
    }

    private static async Task<(int ExitCode, string StdOut, string StdError)> RunSystemctlCaptureAsync(SystemdScope scope, IEnumerable<string> args, CancellationToken cancellationToken)
    {
        var fullArgs = new List<string>();
        if (scope is SystemdScope.User)
        {
            fullArgs.Add("--user");
        }

        fullArgs.AddRange(args);
        return await DockerComposeService.RunProcessCaptureAsync("systemctl", fullArgs, Environment.CurrentDirectory, cancellationToken: cancellationToken);
    }

    private static async Task<string?> TryReadWorkingDirectoryAsync(string unitPath, CancellationToken cancellationToken)
        => await TryReadUnitValueAsync(unitPath, "WorkingDirectory=", cancellationToken);

    private static async Task<string?> TryReadUnitValueAsync(string unitPath, string prefix, CancellationToken cancellationToken)
    {
        try
        {
            var lines = await File.ReadAllLinesAsync(unitPath, cancellationToken);
            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (line.StartsWith(prefix, StringComparison.Ordinal))
                {
                    var value = line[prefix.Length..].Trim();
                    if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
                    {
                        value = value[1..^1];
                    }

                    return string.IsNullOrWhiteSpace(value) ? null : value;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static async Task SaveServiceNameToEnvIfCustomAsync(string workingDirectory, string serviceName, CancellationToken cancellationToken)
    {
        var envPath = Path.Combine(workingDirectory, ".env");
        if (!File.Exists(envPath))
        {
            return;
        }

        var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);
        if (string.Equals(serviceName, DefaultServiceName, StringComparison.Ordinal))
        {
            if (env.GetOrDefault(ServiceNameEnvKey) is not null)
            {
                env.Set(ServiceNameEnvKey, DefaultServiceName);
                await env.SaveAsync(envPath, cancellationToken);
            }

            return;
        }

        env.Set(ServiceNameEnvKey, serviceName);
        await env.SaveAsync(envPath, cancellationToken);
    }

    private static async Task ClearServiceNameFromEnvIfMatchesAsync(string workingDirectory, string serviceName, CancellationToken cancellationToken)
    {
        var envPath = Path.Combine(workingDirectory, ".env");
        if (!File.Exists(envPath))
        {
            return;
        }

        var env = await EnvFile.LoadOrCreateAsync(envPath, cancellationToken);
        if (string.Equals(env.GetOrDefault(ServiceNameEnvKey), serviceName, StringComparison.Ordinal))
        {
            env.Set(ServiceNameEnvKey, string.Empty);
            await env.SaveAsync(envPath, cancellationToken);
        }
    }

    private static string QuoteSystemdExecArg(string path)
    {
        if (!path.Contains(' ', StringComparison.Ordinal) &&
            !path.Contains('"', StringComparison.Ordinal) &&
            !path.Contains('\\', StringComparison.Ordinal))
        {
            return path;
        }

        var escaped = path
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal);
        return $"\"{escaped}\"";
    }

    private static string TrimTrailingSeparator(string path)
        => path.Length > 1 ? path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : path;

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    [GeneratedRegex(@"^[a-zA-Z0-9._@-]+$", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex ValidServiceNameRegex();

    [GeneratedRegex(@"^(?<hour>\d{1,2}):(?<minute>\d{2})(?::(?<second>\d{2}))?$", RegexOptions.ExplicitCapture | RegexOptions.NonBacktracking)]
    private static partial Regex TimeOnlyRegex();
}
