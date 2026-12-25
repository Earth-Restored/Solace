using System.Reflection;

namespace Solace.WebPortal.Common.Features.About;

public sealed record ServerInfo(string Version)
{
    public static ServerInfo FromAssembly(Assembly assembly)
    {
        var infoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+', StringComparison.Ordinal);
            if (plusIndex >= 0)
            {
                infoVersion = infoVersion[..plusIndex];
            }

            if (infoVersion.Length > 1 && (infoVersion[0] is 'v' or 'V') && char.IsAsciiDigit(infoVersion[1]))
            {
                infoVersion = infoVersion[1..];
            }

            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                return new(infoVersion);
            }
        }

        var version = assembly.GetName().Version;
        return new(version is not null ? version.ToString(3) : "0.0.0");
    }
}
