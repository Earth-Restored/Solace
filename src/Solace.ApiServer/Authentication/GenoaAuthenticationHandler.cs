using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Solace.Common.Asp.Auth;
using System.Security.Claims;
using System.Text.Encodings.Web;

namespace Solace.ApiServer.Authentication;

public sealed class GenoaAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private static readonly Task<AuthenticateResult> NoResultTask = Task.FromResult(AuthenticateResult.NoResult());
    private static readonly Task<AuthenticateResult> MissingHeaderTask = Task.FromResult(AuthenticateResult.Fail("Missing Authorization Header"));
    private static readonly Task<AuthenticateResult> InvalidHeaderTask = Task.FromResult(AuthenticateResult.Fail("Invalid Authorization Header"));
    private static readonly Task<AuthenticateResult> InvalidOrExpiredTask = Task.FromResult(AuthenticateResult.Fail("Invalid or expired session token."));

    private readonly CryptoSecrets _cryptoSecrets;
    private readonly TimeProvider _timeProvider;
    private readonly IMemoryCache _cache;

    public GenoaAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, CryptoSecrets cryptoSecrets, TimeProvider timeProvider, IMemoryCache cache)
        : base(options, logger, encoder)
    {
        _cryptoSecrets = cryptoSecrets;
        _timeProvider = timeProvider;
        _cache = cache;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        // skip authentication if endpoint has [AllowAnonymous] attribute
        var endpoint = Context.GetEndpoint();
        if (endpoint?.Metadata?.GetMetadata<IAllowAnonymous>() is not null)
        {
            return NoResultTask;
        }

        // Check if we should really authenticate
        if (endpoint?.Metadata?.GetMetadata<IAuthorizeData>() is null)
        {
            return NoResultTask;
        }

        var authorizationValues = Request.Headers.Authorization;
        if (authorizationValues.Count == 0)
        {
            return MissingHeaderTask;
        }

        var authorizationHeader = authorizationValues.Count == 1 ? authorizationValues[0] : authorizationValues.ToString();
        var authHeader = authorizationHeader.AsSpan().Trim();
        if (!authHeader.StartsWith("Genoa ", StringComparison.OrdinalIgnoreCase))
        {
            return InvalidHeaderTask;
        }

        var tokenSpan = authHeader["Genoa ".Length..].TrimStart();
        if (tokenSpan.IsEmpty)
        {
            return InvalidHeaderTask;
        }

        var tokenString = tokenSpan.ToString();
        var now = _timeProvider.GetUtcNow();

        if (_cache.TryGetValue(tokenString, out CachedToken? cached) && cached is not null)
        {
            if (cached.Expiration < now)
            {
                _cache.Remove(tokenString);
                return InvalidOrExpiredTask;
            }

            return cached.ResultTask;
        }

        if (!GenoaToken.TryValidate(tokenSpan, _cryptoSecrets.GenoaAuthTokenSecret.AsSpan(), now, out var userId, out var expiration))
        {
            return InvalidOrExpiredTask;
        }

        var claims = new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString("D")), };
        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);
        var resultTask = Task.FromResult(AuthenticateResult.Success(ticket));

        _cache.Set(tokenString, new CachedToken(resultTask, expiration), new MemoryCacheEntryOptions
        {
            SlidingExpiration = TimeSpan.FromMinutes(5),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15),
        });

        return resultTask;
    }

    private sealed record CachedToken(Task<AuthenticateResult> ResultTask, DateTimeOffset Expiration);
}
