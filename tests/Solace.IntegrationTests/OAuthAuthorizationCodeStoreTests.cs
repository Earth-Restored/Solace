using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Solace.AuthServer.Features.Live.Login;

namespace Solace.IntegrationTests;

public sealed class OAuthAuthorizationCodeStoreTests
{
    private sealed class FakeTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public DateTimeOffset UtcNow { get; set; } = utcNow;
        public override DateTimeOffset GetUtcNow() => UtcNow;
    }

    [Test]
    public async Task AuthorizationCode_IsSingleUse_Expires_AndEnforcesClientIdAndPkce()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 10, 0, 0, TimeSpan.Zero));
        var store = new OAuthAuthorizationCodeStore(time);
        var profileId = Guid.NewGuid();

        // Single-use + PKCE S256 + client_id binding
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

        var code = store.IssueCode(profileId, "steve", "client-1", "ms-xal-123://auth", challenge, "S256");

        // Wrong PKCE verifier fails and consumes the code (preventing brute force)
        await Assert.That(store.TryConsumeCode(code, "client-1", "ms-xal-123://auth", "wrong-verifier", out _)).IsFalse();
        await Assert.That(store.TryConsumeCode(code, "client-1", "ms-xal-123://auth", verifier, out _)).IsFalse();

        // Valid consumption succeeds exactly once
        var code2 = store.IssueCode(profileId, "steve", "client-1", "ms-xal-123://auth", challenge, "S256");
        await Assert.That(store.TryConsumeCode(code2, "client-1", "ms-xal-123://auth", verifier, out var entry)).IsTrue();
        await Assert.That(entry!.ProfileId).IsEqualTo(profileId);

        // Replay is rejected
        await Assert.That(store.TryConsumeCode(code2, "client-1", "ms-xal-123://auth", verifier, out _)).IsFalse();

        // Expired code is rejected
        var code3 = store.IssueCode(profileId, "steve");
        time.UtcNow += OAuthAuthorizationCodeStore.CodeLifetime + TimeSpan.FromSeconds(1);
        await Assert.That(store.TryConsumeCode(code3, null, null, null, out _)).IsFalse();
    }
}
