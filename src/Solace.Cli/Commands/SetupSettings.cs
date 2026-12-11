namespace Solace.Cli.Commands;

internal sealed class SetupSettings
{
    public string? Mode { get; init; }
    public string? Host { get; init; }
    public string? Https { get; init; }
    public string? CertPath { get; init; }
    public string? KeyPath { get; init; }
    public bool? UseSubdomains { get; init; }
    public int? BaseBuildplatePort { get; init; }
    public int? BuildplatePortCount { get; init; }
    public string? McJarPath { get; init; }
    public bool? AcceptEula { get; init; }
    public string? AdminPassword { get; init; }
    public bool RegenerateCerts { get; init; }
}
