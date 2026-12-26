using System.Security.Claims;

namespace Solace.ApiServer.Utils;

internal static class HttpContextExtensions
{
    public static bool TryGetProfileId(this HttpContext httpContext, out Guid accountId)
    {
        var playerIdString = httpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrEmpty(playerIdString))
        {
            accountId = default;
            return false;
        }

        return Guid.TryParse(playerIdString, out accountId);
    }
}
