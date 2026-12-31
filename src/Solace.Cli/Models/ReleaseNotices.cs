namespace Solace.Cli.Models;

internal sealed record ReleaseNotices(
    string? BreakingChanges,
    string? UpgradeNotes)
{
    public static ReleaseNotices Empty { get; } = new(null, null);

    public bool HasBreakingChanges => !string.IsNullOrWhiteSpace(BreakingChanges);
    public bool HasUpgradeNotes => !string.IsNullOrWhiteSpace(UpgradeNotes);
    public bool HasAny => HasBreakingChanges || HasUpgradeNotes;
}
