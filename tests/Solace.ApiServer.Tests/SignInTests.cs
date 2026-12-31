using System.Collections.Immutable;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Solace.ApiServer.Features.Signin;
using Solace.Common.Asp.Auth;

namespace Solace.ApiServer.Tests;

public sealed class SignInTests
{
    private static CryptoSecrets CreateDummySecrets()
    {
        var s64 = ImmutableArray.Create(new byte[64]);
        var s24 = ImmutableArray.Create(new byte[24]);
        return new CryptoSecrets(s64, s64, s64, s64, s64, s64, s64, s64, s64, s24);
    }

    [Test]
    public async Task SignIn_DefaultsToLocalLoginOnly_WhenConfigOmitted()
    {
        var context = new DefaultHttpContext();
        const string nonGuidTicket = "ABCDEF1234567890-0-0-FAKE-PLAYFAB-SESSION-TICKET";
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes($"{{\"sessionTicket\":\"{nonGuidTicket}\"}}"));

        var config = new ConfigurationBuilder().Build();

        var result = await SignIn.ExecuteAsync(
            new SignIn.Command("signin", context),
            earthDb: null!,
            config,
            CreateDummySecrets(),
            TimeProvider.System,
            NullLogger.Instance,
            CancellationToken.None);

        await Assert.That(result.Result).IsTypeOf<BadRequest>();
    }

    [Test]
    public async Task SignIn_RejectsNullSessionTicket()
    {
        var context = new DefaultHttpContext();
        context.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes("{}"));

        var config = new ConfigurationBuilder().Build();

        var result = await SignIn.ExecuteAsync(
            new SignIn.Command("signin", context),
            earthDb: null!,
            config,
            CreateDummySecrets(),
            TimeProvider.System,
            NullLogger.Instance,
            CancellationToken.None);

        await Assert.That(result.Result).IsTypeOf<BadRequest>();
    }

    [Test]
    public async Task GenoaAuthHandler_IsTokenRevokedOrBanned_ChecksBanAndRevocationTimestamp()
    {
        var now = new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero);
        var tokenExpiration = now.AddHours(1); // issued at `now`

        await Assert.That(Authentication.GenoaAuthenticationHandler.IsTokenRevokedOrBanned(
            new(IsBanned: false, TokensRevokedBefore: null), tokenExpiration)).IsFalse();

        await Assert.That(Authentication.GenoaAuthenticationHandler.IsTokenRevokedOrBanned(
            new(IsBanned: true, TokensRevokedBefore: null), tokenExpiration)).IsTrue();

        // Token issued at `now`, revoked at `now + 1m` -> revoked
        await Assert.That(Authentication.GenoaAuthenticationHandler.IsTokenRevokedOrBanned(
            new(IsBanned: false, TokensRevokedBefore: now.AddMinutes(1)), tokenExpiration)).IsTrue();

        // Token issued at `now`, revoked earlier at `now - 1m` -> still valid
        await Assert.That(Authentication.GenoaAuthenticationHandler.IsTokenRevokedOrBanned(
            new(IsBanned: false, TokensRevokedBefore: now.AddMinutes(-1)), tokenExpiration)).IsFalse();
    }
}
