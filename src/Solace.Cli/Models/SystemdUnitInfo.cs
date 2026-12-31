namespace Solace.Cli.Models;

internal sealed record SystemdUnitInfo(
    string ServiceName,
    SystemdScope Scope,
    string UnitFilePath,
    string? WorkingDirectory
);
