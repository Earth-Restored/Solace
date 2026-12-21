using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;

namespace Solace.Buildplate.Launcher;

internal static partial class PreviewGenerator
{
    private static readonly TimeSpan ProcessTimeout = TimeSpan.FromSeconds(30);

    public static async Task<string?> GeneratePreviewAsync(byte[] serverData, bool isNight, string javaCmd, string fountainBridgeJar, ILogger logger, CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(javaCmd)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        startInfo.ArgumentList.Add("-cp");
        startInfo.ArgumentList.Add(fountainBridgeJar);
        startInfo.ArgumentList.Add("micheal65536.fountain.preview.PreviewGenerator");
        if (isNight)
        {
            startInfo.ArgumentList.Add("-night");
        }

        using var process = new Process
        {
            StartInfo = startInfo,
        };
        try
        {
            if (!process.Start())
            {
                LogFailedToStartProcess(logger);
                return null;
            }

            LogStartedProcess(logger, process.Id);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(ProcessTimeout);
            var timeoutCancellationToken = timeoutCts.Token;

            var readOutputTask = process.ReadAllBytesAsync(timeoutCancellationToken);

            try
            {
                await process.StandardInput.BaseStream.WriteAsync(serverData, timeoutCancellationToken);
                await process.StandardInput.BaseStream.FlushAsync(timeoutCancellationToken);
            }
            catch (IOException)
            {
            }
            finally
            {
                process.StandardInput.Close();
            }

            var (stdout, stderrBytes) = await readOutputTask;
            await process.WaitForExitAsync(timeoutCancellationToken);

            var stderr = Encoding.UTF8.GetString(stderrBytes);
            LogProcessFinished(logger, process.ExitCode);

            if (process.ExitCode is not 0)
            {
                LogProcessFailed(logger, process.ExitCode, stderr);
                return null;
            }

            if (stdout.Length is 0)
            {
                LogEmptyPreviewOutput(logger, stderr);
                return null;
            }

            var previewBase64 = Convert.ToBase64String(stdout);
            LogPreviewGenerated(logger);
            return previewBase64;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            TryKillProcess(process);
            LogProcessTimedOut(logger, exception);
            return null;
        }
        catch (Exception exception)
        {
            TryKillProcess(process);
            LogErrorWhileGeneratingBuildplatePreview(logger, exception);
            return null;
        }
    }

    private static void TryKillProcess(Process process)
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
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to start preview generator subprocess")]
    private static partial void LogFailedToStartProcess(ILogger logger);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Started preview generator subprocess with PID {Pid}")]
    private static partial void LogStartedProcess(ILogger logger, int Pid);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Preview generator subprocess finished with exit code {ExitCode}")]
    private static partial void LogProcessFinished(ILogger logger, int ExitCode);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview generator subprocess failed with exit code {ExitCode}: {Stderr}")]
    private static partial void LogProcessFailed(ILogger logger, int ExitCode, string Stderr);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview generator subprocess produced empty output: {Stderr}")]
    private static partial void LogEmptyPreviewOutput(ILogger logger, string Stderr);

    [LoggerMessage(Level = LogLevel.Error, Message = "Preview generator subprocess timed out")]
    private static partial void LogProcessTimedOut(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error while generating buildplate preview")]
    private static partial void LogErrorWhileGeneratingBuildplatePreview(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Preview generated")]
    private static partial void LogPreviewGenerated(ILogger logger);
}
