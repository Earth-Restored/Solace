using Microsoft.Extensions.Logging.Abstractions;

namespace Solace.Common.Test;

[NotInParallel("EnvVars")]
public sealed class JavaLocatorTests
{
    private static string CreateExecutableFile(string dir, string name)
    {
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, "#!/bin/sh\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    [Test]
    public async Task Locate_ConfiguredExecutableTakesPrecedence()
    {
        var dir = Path.Combine(Path.GetTempPath(), "solace-java-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var exe = CreateExecutableFile(dir, OperatingSystem.IsWindows() ? "java.exe" : "java");
            var result = JavaLocator.Locate(NullLogger.Instance, exe);

            await Assert.That(result).IsEqualTo(Path.GetFullPath(exe));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task Locate_JavaHomeAndFallback()
    {
        var origJavaExe = Environment.GetEnvironmentVariable("JAVA_EXE");
        var origJavaHome = Environment.GetEnvironmentVariable("JAVA_HOME");
        var dir = Path.Combine(Path.GetTempPath(), "solace-javahome-" + Guid.NewGuid().ToString("N"));
        var binDir = Path.Combine(dir, "bin");
        Directory.CreateDirectory(binDir);
        try
        {
            var javaBin = CreateExecutableFile(binDir, OperatingSystem.IsWindows() ? "java.exe" : "java");
            Environment.SetEnvironmentVariable("JAVA_EXE", null);
            Environment.SetEnvironmentVariable("JAVA_HOME", dir);

            if (!OperatingSystem.IsWindows())
            {
                var fromHome = JavaLocator.Locate(NullLogger.Instance);
                await Assert.That(fromHome).IsEqualTo(Path.GetFullPath(javaBin));

                Environment.SetEnvironmentVariable("JAVA_HOME", null);
                var fallback = JavaLocator.Locate(NullLogger.Instance);
                await Assert.That(fallback).IsEqualTo("java");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("JAVA_EXE", origJavaExe);
            Environment.SetEnvironmentVariable("JAVA_HOME", origJavaHome);
            Directory.Delete(dir, recursive: true);
        }
    }
}
