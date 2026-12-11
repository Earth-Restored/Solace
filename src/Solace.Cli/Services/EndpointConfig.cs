namespace Solace.Cli.Services;

internal sealed class EndpointConfig(string name, string envKey, string defaultSubdomain, int defaultPort)
{
    public string Name { get; } = name;
    public string EnvKey { get; } = envKey;
    public string DefaultSubdomain { get; } = defaultSubdomain;
    public int DefaultPort { get; } = defaultPort;

    public string? Subdomain { get; set; }
    public int Port { get; set; } = defaultPort;
    public string? FinalUrl { get; set; }
}
