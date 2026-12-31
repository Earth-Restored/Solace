using Microsoft.AspNetCore.Components;

namespace Solace.WebPortal.Components.Account;

internal sealed class IdentityRedirectManager(NavigationManager navigationManager)
{
    public const string StatusMessageKey = "Identity.StatusMessage";

    public void RedirectTo(string? uri)
    {
        var safeUri = SanitizeLocalRedirectUri(uri, navigationManager.ToBaseRelativePath);
        navigationManager.NavigateTo(safeUri);
    }

    internal static string SanitizeLocalRedirectUri(string? uri, Func<string, string> toBaseRelativePath)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return "/";
        }

        if (char.IsWhiteSpace(uri[0]) || ContainsUnsafeCharacters(uri))
        {
            return "/";
        }

        if (uri.StartsWith("//", StringComparison.Ordinal))
        {
            return "/";
        }

        if (!uri.StartsWith('/') && Uri.TryCreate(uri, UriKind.Absolute, out var absoluteUri))
        {
            if (absoluteUri.Scheme != Uri.UriSchemeHttp && absoluteUri.Scheme != Uri.UriSchemeHttps)
            {
                return "/";
            }

            try
            {
                var baseRelative = toBaseRelativePath(uri);
                if (string.IsNullOrEmpty(baseRelative)
                    || baseRelative.StartsWith("//", StringComparison.Ordinal)
                    || ContainsUnsafeCharacters(baseRelative))
                {
                    return "/";
                }

                return baseRelative;
            }
            catch (ArgumentException)
            {
                return "/";
            }
        }

        if (!Uri.IsWellFormedUriString(uri, UriKind.Relative))
        {
            return "/";
        }

        // Reject scheme-like prefixes before the first path/query/fragment separator (e.g. "javascript:...")
        var firstDelimiter = uri.IndexOfAny(['/', '?', '#']);
        var colonIndex = uri.IndexOf(':', StringComparison.Ordinal);
        if (colonIndex >= 0 && (firstDelimiter < 0 || colonIndex < firstDelimiter))
        {
            return "/";
        }

        return uri;
    }

    private static bool ContainsUnsafeCharacters(string value)
    {
        foreach (var @char in value)
        {
            if (@char is '\\' || char.IsControl(@char))
            {
                return true;
            }
        }

        return false;
    }

    public void RedirectTo(string uri, Dictionary<string, object?> queryParameters)
    {
        var uriWithoutQuery = navigationManager.ToAbsoluteUri(uri).GetLeftPart(UriPartial.Path);
        var newUri = navigationManager.GetUriWithQueryParameters(uriWithoutQuery, queryParameters);
        RedirectTo(newUri);
    }

    private string CurrentPath => navigationManager.ToAbsoluteUri(navigationManager.Uri).GetLeftPart(UriPartial.Path);

    public void RedirectToCurrentPage()
        => RedirectTo(CurrentPath);
}
