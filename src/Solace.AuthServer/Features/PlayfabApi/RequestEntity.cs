using System.Text.Json.Serialization;

namespace Solace.AuthServer.Features.PlayfabApi;

[JsonNamingPolicy(JsonKnownNamingPolicy.PascalCase)]
public sealed record RequestEntity(
    Guid? Id,
    string Type
);