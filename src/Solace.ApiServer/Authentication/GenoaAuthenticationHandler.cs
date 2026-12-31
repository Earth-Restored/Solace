using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Solace.Common.Asp.Auth;
using Solace.Db.Earth;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace Solace.ApiServer.Authentication;

public sealed class GenoaAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private static readonly AuthenticateResult NoResult = AuthenticateResult.NoResult();
    private static readonly AuthenticateResult MissingHeader = AuthenticateResult.Fail("Missing Authorization Header");
    private static readonly AuthenticateResult InvalidHeader = AuthenticateResult.Fail("Invalid Authorization Header");
    private static readonly AuthenticateResult InvalidOrExpired = AuthenticateResult.Fail("Invalid or expired session token.");
    private static readonly AuthenticateResult AccountRevoked = AuthenticateResult.Fail("Account is banned or session revoked.");

    private static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan ProfileStatusCacheTtl = TimeSpan.FromSeconds(30);

    private readonly CryptoSecrets _cryptoSecrets;
    private readonly TimeProvider _timeProvider;
    private readonly IMemoryCache _cache;
    private readonly IDbContextFactory<EarthDbContext> _earthDbFactory;

    public GenoaAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        CryptoSecrets cryptoSecrets,
        TimeProvider timeProvider,
        IMemoryCache cache,
        IDbContextFactory<EarthDbContext> earthDbFactory)
        : base(options, logger, encoder)
    {
        _cryptoSecrets = cryptoSecrets;
        _timeProvider = timeProvider;
        _cache = cache;
        _earthDbFactory = earthDbFactory;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // skip authentication if endpoint has [AllowAnonymous] attribute
        var endpoint = Context.GetEndpoint();
        if (endpoint?.Metadata?.GetMetadata<IAllowAnonymous>() is not null)
        {
            return NoResult;
        }

        // Check if we should really authenticate
        if (endpoint?.Metadata?.GetMetadata<IAuthorizeData>() is null)
        {
            return NoResult;
        }

        var authorizationValues = Request.Headers.Authorization;
        if (authorizationValues.Count == 0)
        {
            return MissingHeader;
        }

        var authorizationHeader = authorizationValues.Count == 1 ? authorizationValues[0] : authorizationValues.ToString();
        var authHeader = authorizationHeader.AsSpan().Trim();
        if (!authHeader.StartsWith("Genoa ", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidHeader;
        }

        var tokenSpan = authHeader["Genoa ".Length..].TrimStart();
        if (tokenSpan.IsEmpty)
        {
            return InvalidHeader;
        }

        var tokenString = tokenSpan.ToString();
        var now = _timeProvider.GetUtcNow();

        Guid userId;
        DateTimeOffset expiration;
        AuthenticateResult authResult;

        if (_cache.TryGetValue(tokenString, out CachedToken? cached) && cached is not null)
        {
            if (cached.Expiration < now)
            {
                _cache.Remove(tokenString);
                return InvalidOrExpired;
            }

            userId = cached.UserId;
            expiration = cached.Expiration;
            authResult = cached.Result;
        }
        else
        {
            if (!GenoaToken.TryValidate(tokenSpan, _cryptoSecrets.GenoaAuthTokenSecret.AsSpan(), now, out userId, out expiration))
            {
                return InvalidOrExpired;
            }

            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")), };
            var identity = new ClaimsIdentity(claims, Scheme.Name);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, Scheme.Name);
            authResult = AuthenticateResult.Success(ticket);

            _cache.Set(tokenString, new CachedToken(userId, authResult, expiration), new MemoryCacheEntryOptions
            {
                SlidingExpiration = TimeSpan.FromMinutes(5),
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15),
            });
        }

        var profileStatus = await GetProfileAuthStatusAsync(userId, Context.RequestAborted);
        if (profileStatus is null || IsTokenRevokedOrBanned(profileStatus, expiration))
        {
            _cache.Remove(tokenString);
            return AccountRevoked;
        }

        return authResult;
    }

    internal static bool IsTokenRevokedOrBanned(ProfileAuthStatus status, DateTimeOffset tokenExpiration)
    {
        if (status.IsBanned)
        {
            return true;
        }

        if (status.TokensRevokedBefore is { } revokedBefore)
        {
            var estimatedIssuedAt = tokenExpiration - TokenLifetime;
            if (estimatedIssuedAt < revokedBefore)
            {
                return true;
            }
        }

        return false;
    }

    private async Task<ProfileAuthStatus?> GetProfileAuthStatusAsync(Guid userId, CancellationToken cancellationToken)
    {
        var cacheKey = ("profile_auth_status", userId);
        if (_cache.TryGetValue(cacheKey, out ProfileAuthStatus? cached))
        {
            return cached;
        }

        await using var earthDb = await _earthDbFactory.CreateDbContextAsync(cancellationToken);
        var status = await earthDb.Profiles
            .AsNoTracking()
            .Where(profile => profile.Id == userId)
            .Select(profile => new ProfileAuthStatus(profile.IsBanned, profile.TokensRevokedBefore))
            .FirstOrDefaultAsync(cancellationToken);

        _cache.Set(cacheKey, status, new MemoryCacheEntryOptions
        {
            AbsoluteExpirationRelativeToNow = ProfileStatusCacheTtl,
        });

        return status;
    }

    internal sealed record ProfileAuthStatus(bool IsBanned, DateTimeOffset? TokensRevokedBefore);

    private sealed record CachedToken(Guid UserId, AuthenticateResult Result, DateTimeOffset Expiration);
}
