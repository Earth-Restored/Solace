namespace Solace.Cli.Services;

internal sealed record SystemdUnitInfo(
    string ServiceName,
    SystemdScope Scope,
    string UnitFilePath,
    string? WorkingDirectory
);
