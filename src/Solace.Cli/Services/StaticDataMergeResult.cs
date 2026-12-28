namespace Solace.Cli.Services;

internal sealed record StaticDataMergeResult(
    int Copied,
    int Deleted,
    int Preserved,
    int Merged
);
