using System.Globalization;

namespace Solace.Mobile.Android.Services;

public static class JavaRuntimeManager
{
    public const int DefaultBuildplateMaxMemoryMb = 1536;
    public const string SetupJavaOptions = "-Xms64m -Xmx384m -XX:+UseSerialGC -XX:MaxMetaspaceSize=128m";
    public const string UpdaterJavaOptions = "-Xms64m -Xmx384m -XX:+UseSerialGC -XX:MaxMetaspaceSize=128m";
    public const string BridgeJavaOptions = "-Xms64m -Xmx192m -XX:+UseSerialGC -XX:MaxMetaspaceSize=96m";

    public static string GetJavaHome(string filesDir)
        => Path.Combine(filesDir, "jre21");

    public static string GetLauncherPath(string nativeLibDir)
        => Path.Combine(nativeLibDir, "libjava_launcher.so");

    public static string BuildFabricJavaOptions(int maxMemoryMb)
    {
        var clamped = int.Clamp(maxMemoryMb, 512, 4096);
        var minMemoryMb = int.Min(256, clamped);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"-Xms{minMemoryMb}m -Xmx{clamped}m -XX:+UseG1GC -XX:MaxGCPauseMillis=50 -XX:+UseStringDeduplication -XX:MaxMetaspaceSize=256m -XX:ActiveProcessorCount=2");
    }

    public static bool IsInstalled(string nativeLibDir, string filesDir)
    {
        if (!File.Exists(GetLauncherPath(nativeLibDir)))
        {
            return false;
        }

        var javaHome = GetJavaHome(filesDir);
        var hasJli = File.Exists(Path.Combine(javaHome, "lib", "libjli.so"))
            || File.Exists(Path.Combine(javaHome, "lib", "jli", "libjli.so"));
        var hasJvm = File.Exists(Path.Combine(javaHome, "lib", "server", "libjvm.so"));
        return hasJli && hasJvm;
    }

    public static void ConfigureProcessEnvironment(string nativeLibDir, string filesDir, string cacheDir)
    {
        var javaHome = GetJavaHome(filesDir);
        Environment.SetEnvironmentVariable("JAVA_HOME", javaHome);
        Environment.SetEnvironmentVariable("TMPDIR", Path.Combine(cacheDir, "tmp"));

        var libPaths = new[]
        {
            Path.Combine(javaHome, "lib"),
            Path.Combine(javaHome, "lib", "server"),
            Path.Combine(javaHome, "lib", "jli"),
            nativeLibDir,
            Environment.GetEnvironmentVariable("LD_LIBRARY_PATH") ?? string.Empty,
        };

        var joined = string.Join(':', libPaths.Where(static p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.Ordinal));
        Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", joined);
    }

    public static void SetNativeLibrariesReadOnly(string javaHome)
    {
        foreach (var soFile in Directory.EnumerateFiles(javaHome, "*.so*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetUnixFileMode(soFile, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }
            catch
            {
            }
        }
    }
}
