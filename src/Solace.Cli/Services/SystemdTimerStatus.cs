namespace Solace.Cli.Services;

internal sealed record SystemdTimerStatus(
    string TimerUnitName,
    string ActiveState,
    string UnitFileState,
    string? NextElapse,
    string? Schedule
)
{
    public bool IsActive => string.Equals(ActiveState, "active", StringComparison.OrdinalIgnoreCase);
}
