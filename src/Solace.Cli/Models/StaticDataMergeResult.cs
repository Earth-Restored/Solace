namespace Solace.Cli.Models;

internal sealed record StaticDataMergeResult(
    int Copied,
    int Deleted,
    int Preserved,
    int Merged
);
