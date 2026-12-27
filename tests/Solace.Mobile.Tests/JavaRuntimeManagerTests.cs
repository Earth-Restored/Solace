using Solace.Mobile.Android.Services;

namespace Solace.Mobile.Tests;

public sealed class JavaRuntimeManagerTests
{
    [Test]
    public async Task BuildFabricJavaOptions_ClampsMemoryBounds()
    {
        var tooLow = JavaRuntimeManager.BuildFabricJavaOptions(128);
        await Assert.That(tooLow).Contains("-Xmx512m");
        await Assert.That(tooLow).Contains("-Xms256m");

        var normal = JavaRuntimeManager.BuildFabricJavaOptions(1536);
        await Assert.That(normal).Contains("-Xmx1536m");

        var tooHigh = JavaRuntimeManager.BuildFabricJavaOptions(16384);
        await Assert.That(tooHigh).Contains("-Xmx4096m");
    }

    [Test]
    public async Task IsInstalled_ChecksLauncherJliAndJvmLibraries()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"solace-jre-test-{Guid.NewGuid():N}");
        var nativeLibDir = Path.Combine(dir, "native");
        var filesDir = Path.Combine(dir, "files");
        Directory.CreateDirectory(nativeLibDir);
        Directory.CreateDirectory(filesDir);
        try
        {
            await Assert.That(JavaRuntimeManager.IsInstalled(nativeLibDir, filesDir)).IsFalse();

            await File.WriteAllBytesAsync(JavaRuntimeManager.GetLauncherPath(nativeLibDir), [1]);
            await Assert.That(JavaRuntimeManager.IsInstalled(nativeLibDir, filesDir)).IsFalse();

            var jreLib = Path.Combine(JavaRuntimeManager.GetJavaHome(filesDir), "lib");
            var jreServer = Path.Combine(jreLib, "server");
            Directory.CreateDirectory(jreServer);
            await File.WriteAllBytesAsync(Path.Combine(jreLib, "libjli.so"), [1]);
            await File.WriteAllBytesAsync(Path.Combine(jreServer, "libjvm.so"), [1]);

            await Assert.That(JavaRuntimeManager.IsInstalled(nativeLibDir, filesDir)).IsTrue();
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
