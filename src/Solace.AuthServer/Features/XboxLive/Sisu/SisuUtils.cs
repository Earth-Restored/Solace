using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Http.HttpResults;

namespace Solace.AuthServer.Features.XboxLive.Sisu;

internal static class SisuUtils
{
    // XAL's JSON parser doesn't decode \u escapes, so & in the redirect URL must be written as-is
    private static readonly JsonSerializerOptions RelaxedJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // XAL rejects the authorize response unless the title id matches its own config (xboxservices.config TitleId)
    public static string GetTitleId(string appId)
        => appId.ToLowerInvariant() switch
        {
            "0000000040281e53" => "1712756451", // Minecraft Earth iOS
            _ => "2037747551", // Minecraft Earth Android, as in AuthenticateTitle
        };

    public static ContentHttpResult RelaxedJson(object value)
        => TypedResults.Content(JsonSerializer.Serialize(value, RelaxedJsonOptions), "application/json");
}
