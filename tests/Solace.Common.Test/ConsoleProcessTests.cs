using System.Runtime.Versioning;

namespace Solace.Common.Test;

public sealed class ConsoleProcessTests
{
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("windows")]
    [SupportedOSPlatform("android")]
    private static ConsoleProcess CreateProcess(bool useShellExecute, bool redirect)
        => new("echo", useShellExecute, redirect);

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
                _ = CreateProcess(useShellExecute: true, redirect: true);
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

    [Test]
    public async Task Execute_PassesShellMetacharactersLiterallyViaArgumentList()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsWindows() && !OperatingSystem.IsAndroid())
        {
            return;
        }

        using var proc = CreateProcess(useShellExecute: false, redirect: true);
        var output = new List<string>();
        proc.StandartTextReceived += (_, e) =>
        {
            if (e.Data is not null)
            {
                output.Add(e.Data);
            }
        };

        const string literalArg = "`id` $(whoami) \"quoted\"";
        proc.Execute(workingDir: null, literalArg);
        await proc.WaitForExitAsync();

        await Assert.That(proc.ExitCode).IsEqualTo(0);
        await Assert.That(string.Join("\n", output)).Contains(literalArg);
    }
}
