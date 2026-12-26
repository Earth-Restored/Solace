namespace Solace.ApiServer.Tests;

public sealed class ProfileIdTranslatorTests
{
    [Test]
    public async Task ToGuidAndToHex_HandlesEmptyGuidShortHexAndArbitraryStrings()
    {
        await Assert.That(ProfileIdTranslator.ToGuid("")).IsEqualTo(Guid.Empty);
        await Assert.That(ProfileIdTranslator.ToHex(Guid.Empty)).IsEqualTo(string.Empty);

        var guid = Guid.NewGuid();
        await Assert.That(ProfileIdTranslator.ToGuid(guid.ToString())).IsEqualTo(guid);

        var shortHexGuid = ProfileIdTranslator.ToGuid("1A2B3C");
        await Assert.That(ProfileIdTranslator.ToHex(shortHexGuid)).IsEqualTo("1a2b3c");

        // Arbitrary non-hex string is deterministically hashed
        var hash1 = ProfileIdTranslator.ToGuid("player-with-long-id@example.com");
        var hash2 = ProfileIdTranslator.ToGuid("player-with-long-id@example.com");
        await Assert.That(hash1).IsEqualTo(hash2);
        await Assert.That(hash1).IsNotEqualTo(Guid.Empty);
    }
}
