using Solace.ApiServer.Authentication;

namespace Solace.ApiServer.Tests;

public sealed class GenoaTokenTests
{
    private static readonly byte[] Secret = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly byte[] WrongSecret = [.. Enumerable.Range(100, 32).Select(i => (byte)i)];

    [Test]
    public async Task CreateAndValidate_ValidToken_Succeeds()
    {
        var userId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var expires = now.AddHours(1);

        var token = GenoaToken.Create(userId, expires, Secret);
        await Assert.That(token.Length).IsEqualTo(76);

        var ok = GenoaToken.TryValidate(token, Secret, now, out var parsedUserId, out var parsedExp);
        await Assert.That(ok).IsTrue();
        await Assert.That(parsedUserId).IsEqualTo(userId);
        await Assert.That(parsedExp).IsEqualTo(expires);
    }

    [Test]
    public async Task TryValidate_ExpiredWrongSecretOrTampered_ReturnsFalse()
    {
        var userId = Guid.NewGuid();
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var expires = now.AddMinutes(30);
        var token = GenoaToken.Create(userId, expires, Secret);

        // Expired
        await Assert.That(GenoaToken.TryValidate(token, Secret, expires.AddSeconds(1), out _, out _)).IsFalse();

        // Wrong secret
        await Assert.That(GenoaToken.TryValidate(token, WrongSecret, now, out _, out _)).IsFalse();

        // Tampered character
        var chars = token.ToCharArray();
        chars[10] = chars[10] == 'A' ? 'B' : 'A';
        await Assert.That(GenoaToken.TryValidate(new string(chars), Secret, now, out _, out _)).IsFalse();

        // Wrong length
        await Assert.That(GenoaToken.TryValidate("too-short", Secret, now, out _, out _)).IsFalse();
    }
}
