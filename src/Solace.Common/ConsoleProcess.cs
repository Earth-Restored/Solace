using System.Diagnostics;
using System.Globalization;
using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using Solace.Common.Utils;

namespace Solace.Common;

// from https://stackoverflow.com/a/50311340/15878562
public sealed class ConsoleProcess : IDisposable
{
    public readonly Process Process = new();

    public bool IORedirected { get; }

    public event DataReceivedEventHandler? ErrorTextReceived
    {
        add => Process.ErrorDataReceived += value;
        remove => Process.ErrorDataReceived -= value;
    }

    public event EventHandler? ProcessExited;

    public event DataReceivedEventHandler? StandartTextReceived
    {
        add => Process.OutputDataReceived += value;
        remove => Process.OutputDataReceived -= value;
    }

    public int? ExitCode
    {
        get
        {
            try
            {
                return Process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    public string ExitCodeText => ExitCode is { } exitCode ? exitCode.ToString(CultureInfo.InvariantCulture) : "Unknown";

    public int Id => Process.Id;

    private bool _running;

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    public ConsoleProcess(string appName, bool useShellExecute = false, bool redirect = true)
    {
        if (redirect && useShellExecute)
        {
            throw new InvalidOperationException("Can't redirect std in/out when useShellExecute is true");
        }

        IORedirected = redirect;

        Process.StartInfo = new ProcessStartInfo(appName)
        {
            RedirectStandardError = redirect,
            RedirectStandardInput = redirect,
            RedirectStandardOutput = redirect,
            UseShellExecute = useShellExecute,
            CreateNoWindow = !useShellExecute,
            KillOnParentExit = true,
        };

        Process.EnableRaisingEvents = true;
        Process.Exited += ProcessOnExited;
    }

    [SupportedOSPlatform("android")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    public void Execute(string? workingDir, params ReadOnlySpan<string> args)
    {
        if (_running)
        {
            throw new InvalidOperationException("Process is still Running. Please wait for the process to complete.");
        }

        if (!string.IsNullOrEmpty(workingDir))
        {
            Process.StartInfo.WorkingDirectory = workingDir;
        }

        Process.StartInfo.ArgumentList.Clear();
        foreach (var arg in args)
        {
            Process.StartInfo.ArgumentList.Add(arg);
        }

        Process.Start();
        _running = true;

        if (IORedirected)
        {
            Process.BeginOutputReadLine();
            Process.BeginErrorReadLine();
        }
    }

    public void Write(string data)
    {
        if (!IORedirected)
        {
            throw new InvalidOperationException($"Can't write, because {nameof(IORedirected)} is false");
        }

        if (data is null)
        {
            return;
        }

        Process.StandardInput.Write(data);
        Process.StandardInput.Flush();
    }

    public void WriteLine(string data)
        => Write(data + Environment.NewLine);

    private void OnProcessExited()
        => ProcessExited?.Invoke(this, EventArgs.Empty);

    private void ProcessOnExited(object? sender, EventArgs eventArgs)
        => OnProcessExited();

    public async Task WaitForExitAsync(CancellationToken cancellationToken = default)
        => await Process.WaitForExitAsync(cancellationToken);

    public async Task StopNoWaitAsync(ILogger logger, int timeout = 15 * 1000, CancellationToken cancellationToken = default)
        => await Process.StopGracefullyOrKillAsync(TimeSpan.FromMilliseconds(timeout), logger, cancellationToken);

    public async Task StopAndWaitAsync(ILogger logger, int timeout = 15 * 1000, CancellationToken cancellationToken = default)
        => await Process.StopGracefullyOrKillAndWaitAsync(TimeSpan.FromMilliseconds(timeout), logger, cancellationToken);

    public void Dispose()
        => Process.Dispose();
}
