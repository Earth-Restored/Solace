using System.Globalization;
using System.Net;

namespace Solace.ServiceDefaults;

public static class HealthCheckProbe
{
    public static bool TryRun(string[] args, out int exitCode)
    {
        var isHealthCheck = false;
        var useHttp2 = false;
        string? url = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--healthcheck", StringComparison.OrdinalIgnoreCase))
            {
                isHealthCheck = true;
            }
            else if (string.Equals(args[i], "--http2", StringComparison.OrdinalIgnoreCase))
            {
                useHttp2 = true;
            }
            else if (string.Equals(args[i], "--healthcheck-url", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                url = args[++i];
            }
        }

        if (!isHealthCheck)
        {
            exitCode = 0;
            return false;
        }

        exitCode = ProbeAsync(url ?? ResolveDefaultHealthUrl(), useHttp2).GetAwaiter().GetResult();
        return true;
    }

    private static string ResolveDefaultHealthUrl()
    {
        var ports = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")
            ?? Environment.GetEnvironmentVariable("HTTP_PORTS");

        var port = ports
            ?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .FirstOrDefault();

        if (!int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedPort) || parsedPort is <= 0 or > 65535)
        {
            parsedPort = 8080;
        }

        return string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{parsedPort}/health");
    }

    private static async Task<int> ProbeAsync(string url, bool useHttp2)
    {
        try
        {
            using var client = new HttpClient
            {
                Timeout = TimeSpan.FromSeconds(4),
            };

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (useHttp2)
            {
                request.Version = HttpVersion.Version20;
                request.VersionPolicy = HttpVersionPolicy.RequestVersionExact;
            }

            using var response = await client.SendAsync(request);
            return response.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }
}
