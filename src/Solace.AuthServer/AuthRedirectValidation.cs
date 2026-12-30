namespace Solace.AuthServer;

public static class AuthRedirectValidation
{
    public const string DefaultReturnUrl = "/login.live.com/ppsecure/InlineConnect.srf";

    public static string SanitizeLocalReturnUrl(string? returnUrl, string fallback = DefaultReturnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return fallback;
        }

        if (!returnUrl.StartsWith('/') || returnUrl.StartsWith("//", StringComparison.Ordinal))
        {
            return fallback;
        }

        foreach (var @char in returnUrl)
        {
            if (@char is '\\' || char.IsControl(@char))
            {
                return fallback;
            }
        }

        return returnUrl;
    }
}
