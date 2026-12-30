using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;

namespace Solace.AuthServer.Features.Live.Login;

public sealed class OAuthAuthorizationCodeStore(TimeProvider timeProvider)
{
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
    private const int MaxStoredCodes = 4096;

    private readonly ConcurrentDictionary<string, AuthCodeEntry> _codes = new(StringComparer.Ordinal);

    public sealed record AuthCodeEntry(
        Guid ProfileId,
        string Username,
        string? ClientId,
        string? RedirectUri,
        string? CodeChallenge,
        string? CodeChallengeMethod,
        DateTimeOffset ExpiresAt
    );

    public string IssueCode(
        Guid profileId,
        string username,
        string? clientId = null,
        string? redirectUri = null,
        string? codeChallenge = null,
        string? codeChallengeMethod = null)
    {
        var now = timeProvider.GetUtcNow();
        PruneExpired(now);

        if (_codes.Count >= MaxStoredCodes)
        {
            // Evict oldest expired/stale entries if flooded
            foreach (var key in _codes.Keys.Take(_codes.Count - MaxStoredCodes + 1))
            {
                _codes.TryRemove(key, out _);
            }
        }

        var code = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var entry = new AuthCodeEntry(
            profileId,
            username,
            string.IsNullOrWhiteSpace(clientId) ? null : clientId,
            string.IsNullOrWhiteSpace(redirectUri) ? null : redirectUri,
            string.IsNullOrWhiteSpace(codeChallenge) ? null : codeChallenge,
            string.IsNullOrWhiteSpace(codeChallengeMethod) ? null : codeChallengeMethod,
            now + CodeLifetime);

        _codes[code] = entry;
        return code;
    }

    public bool TryConsumeCode(string? code, string? clientId, string? redirectUri, string? codeVerifier, [NotNullWhen(true)] out AuthCodeEntry? entry)
    {
        entry = null;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        if (!_codes.TryRemove(code, out var stored))
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        if (stored.ExpiresAt < now)
        {
            return false;
        }

        if (stored.ClientId is not null
            && !string.IsNullOrEmpty(clientId)
            && !string.Equals(stored.ClientId, clientId, StringComparison.Ordinal))
        {
            return false;
        }

        if (stored.RedirectUri is not null
            && !string.IsNullOrEmpty(redirectUri)
            && !string.Equals(stored.RedirectUri, redirectUri, StringComparison.Ordinal))
        {
            return false;
        }

        if (stored.CodeChallenge is not null && !VerifyPkce(stored.CodeChallenge, stored.CodeChallengeMethod, codeVerifier))
        {
            return false;
        }

        entry = stored;
        return true;
    }

    private static bool VerifyPkce(string expectedChallenge, string? method, string? codeVerifier)
    {
        if (string.IsNullOrEmpty(codeVerifier))
        {
            return false;
        }

        if (string.IsNullOrEmpty(method) || string.Equals(method, "plain", StringComparison.OrdinalIgnoreCase))
        {
            return CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(codeVerifier),
                Encoding.UTF8.GetBytes(expectedChallenge));
        }

        if (string.Equals(method, "S256", StringComparison.OrdinalIgnoreCase))
        {
            var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
            var computed = WebEncoders.Base64UrlEncode(hash);
            return CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(computed),
                Encoding.ASCII.GetBytes(expectedChallenge));
        }

        return false;
    }

    private void PruneExpired(DateTimeOffset now)
    {
        foreach (var (key, value) in _codes)
        {
            if (value.ExpiresAt < now)
            {
                _codes.TryRemove(key, out _);
            }
        }
    }
}
