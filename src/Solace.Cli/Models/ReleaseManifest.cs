using System.Text.Json.Serialization;

namespace Solace.Cli.Models;

#pragma warning disable MA0048 // Related JSON DTOs grouped together
internal sealed record ReleaseManifest(
    string Version,
    string Channel,
    string Commit,
    DateTimeOffset PublishedAt,
    SortedDictionary<string, string> StaticDataFiles
);

internal sealed record UpdateCheckCache(
    DateTimeOffset LastCheckedUtc,
    string? LatestTag,
    string? ReleaseUrl,
    string Channel
);

internal sealed class GitHubRelease
{
    [JsonPropertyName("tag_name")]
    public string TagName { get; set; } = "";

    [JsonPropertyName("html_url")]
    public string HtmlUrl { get; set; } = "";

    [JsonPropertyName("prerelease")]
    public bool Prerelease { get; set; }

    [JsonPropertyName("draft")]
    public bool Draft { get; set; }

    [JsonPropertyName("assets")]
    public List<GitHubAsset> Assets { get; set; } = [];
}

internal sealed class GitHubAsset
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("browser_download_url")]
    public string BrowserDownloadUrl { get; set; } = "";

    [JsonPropertyName("size")]
    public long Size { get; set; }
}

internal sealed class DockerComposePsEntry
{
    [JsonPropertyName("Name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("Service")]
    public string Service { get; set; } = "";

    [JsonPropertyName("State")]
    public string State { get; set; } = "";

    [JsonPropertyName("Health")]
    public string Health { get; set; } = "";

    [JsonPropertyName("Status")]
    public string Status { get; set; } = "";

    [JsonPropertyName("ExitCode")]
    public int? ExitCode { get; set; }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(ReleaseManifest))]
[JsonSerializable(typeof(UpdateCheckCache))]
[JsonSerializable(typeof(GitHubRelease))]
[JsonSerializable(typeof(List<GitHubRelease>))]
[JsonSerializable(typeof(DockerComposePsEntry))]
[JsonSerializable(typeof(List<DockerComposePsEntry>))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
