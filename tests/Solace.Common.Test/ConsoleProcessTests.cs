using System.Runtime.Versioning;
using Microsoft.Extensions.Logging.Abstractions;

namespace Solace.Common.Test;

public sealed class ConsoleProcessTests
{
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("android")]
    private static ConsoleProcess CreateProcess(bool useShellExecute, bool redirect, bool openInNewWindow = false)
        => new("echo", NullLogger.Instance, useShellExecute, redirect, openInNewWindow);

    [Test]
    public async Task Constructor_OpenInNewWindowAndRedirect_ThrowsInvalidOperationException()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())
        {
            return;
        }

        Action action = () =>
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsAndroid())
            {
                _ = CreateProcess(useShellExecute: false, redirect: true, openInNewWindow: true);
            }
        };

        await Assert.That(action).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Constructor_RedirectAndUseShellExecute_ThrowsInvalidOperationException()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())
        {
            return;
        }

        Action action = () =>
        {
            if (OperatingSystem.IsLinux() || OperatingSystem.IsWindows() || OperatingSystem.IsAndroid())
            {
                _ = CreateProcess(useShellExecute: true, redirect: true, openInNewWindow: false);
            }
        };

        await Assert.That(action).Throws<InvalidOperationException>();
    }

    [Test]
    public async Task Write_WhenNotRedirected_ThrowsInvalidOperationException()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())
        {
            return;
        }

        using var proc = CreateProcess(useShellExecute: false, redirect: false);

        await Assert.That(proc.ExitCode).IsNull();
        await Assert.That(proc.ExitCodeText).IsEqualTo("Unknown");

        Action writeAction = () => proc.Write("hello");
        Action writeLineAction = () => proc.WriteLine("hello");

        await Assert.That(writeAction).Throws<InvalidOperationException>();
        await Assert.That(writeLineAction).Throws<InvalidOperationException>();
    }
}
