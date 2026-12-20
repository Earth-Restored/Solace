namespace Solace.Cli.Services;

internal static class InstallDirectory
{
    private static readonly string[] MarkerFiles =
    [
        DockerComposeService.MainComposeFile,
        "docker-compose.yml",
        ".env",
        "release.json",
    ];

    public static string Resolve()
    {
        var envDir = Environment.GetEnvironmentVariable("SOLACE_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
        {
            return Path.GetFullPath(envDir);
        }

        var currentDirectory = Environment.CurrentDirectory;
        if (HasInstallationMarkers(currentDirectory))
        {
            return currentDirectory;
        }

        var executableDirectory = GetResolvedExecutableDirectory();
        if (!string.IsNullOrEmpty(executableDirectory) && HasInstallationMarkers(executableDirectory))
        {
            return executableDirectory;
        }

        return currentDirectory;
    }

    public static string? GetResolvedExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return null;
        }

        try
        {
            var resolved = File.ResolveLinkTarget(processPath, returnFinalTarget: true);
            return resolved?.FullName ?? Path.GetFullPath(processPath);
        }
        catch
        {
            return Path.GetFullPath(processPath);
        }
    }

    private static string? GetResolvedExecutableDirectory()
    {
        var executablePath = GetResolvedExecutablePath();
        return string.IsNullOrEmpty(executablePath) ? null : Path.GetDirectoryName(executablePath);
    }

    private static bool HasInstallationMarkers(string directory)
    {
        foreach (var marker in MarkerFiles)
        {
            if (File.Exists(Path.Combine(directory, marker)))
            {
                return true;
            }
        }

        return false;
    }
}
