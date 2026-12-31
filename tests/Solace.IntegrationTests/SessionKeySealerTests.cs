using System.Collections.Immutable;
using System.Security.Cryptography;
using Solace.AuthServer.Features.Live.Login;

namespace Solace.IntegrationTests;

public sealed class SessionKeySealerTests
{
    [Test]
    public async Task SealAndUnseal_RoundTripsAndRejectsTamperingOrWrongSecret()
    {
        var secretA = ImmutableArray.Create(RandomNumberGenerator.GetBytes(64));
        var secretB = ImmutableArray.Create(RandomNumberGenerator.GetBytes(64));

        var sessionKey = SessionKeySealer.GenerateSessionKey();
        await Assert.That(sessionKey.Length).IsEqualTo(SessionKeySealer.SessionKeyLength);

        var sealed1 = SessionKeySealer.Seal(sessionKey, secretA);
        var sealed2 = SessionKeySealer.Seal(sessionKey, secretA);

        // Random nonces ensure distinct ciphertexts for the same key
        await Assert.That(sealed1).IsNotEqualTo(sealed2);

        await Assert.That(SessionKeySealer.TryUnseal(sealed1, secretA, out var unsealed)).IsTrue();
        await Assert.That(unsealed!.SequenceEqual(sessionKey)).IsTrue();

        // Wrong server secret fails authentication tag verification
        await Assert.That(SessionKeySealer.TryUnseal(sealed1, secretB, out _)).IsFalse();

        // Tampered payload fails authentication tag verification
        var bytes = Convert.FromBase64String(sealed1);
        bytes[^1] ^= 0xFF;
        var tampered = Convert.ToBase64String(bytes);
        await Assert.That(SessionKeySealer.TryUnseal(tampered, secretA, out _)).IsFalse();

        // Malformed inputs fail cleanly
        await Assert.That(SessionKeySealer.TryUnseal(null, secretA, out _)).IsFalse();
        await Assert.That(SessionKeySealer.TryUnseal("not-base64!!!", secretA, out _)).IsFalse();
    }
}
