namespace Solace.Cli.Services;

internal sealed record SystemdUnitStatus(
    SystemdUnitInfo Unit,
    string ActiveState,
    string UnitFileState
)
{
    public bool IsActive => string.Equals(ActiveState, "active", StringComparison.OrdinalIgnoreCase);
}
