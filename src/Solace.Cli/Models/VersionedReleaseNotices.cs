namespace Solace.Cli.Models;

internal sealed record VersionedReleaseNotices(
    string TagName,
    ReleaseNotices Notices);
