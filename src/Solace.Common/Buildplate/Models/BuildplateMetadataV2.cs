using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Solace.Buildplate.Model;
#pragma warning restore IDE0130 // Namespace does not match folder structure

public sealed record BuildplateMetadataV2(
    [property: JsonPropertyName("size")] int Size,
    [property: JsonPropertyName("offset")] int Offset,
    [property: JsonPropertyName("night")] bool Night,
    [property: JsonPropertyName("name")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name = null,
    [property: JsonPropertyName("requiredLevel")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? RequiredLevel = null,
    [property: JsonPropertyName("adventure")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AdventureMetadata? Adventure = null
);
