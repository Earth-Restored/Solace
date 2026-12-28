using Solace.Mobile.Android.Services;

namespace Solace.Mobile.Tests;

public sealed class MobileSettingsStoreTests
{
    private static string CreateTempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), $"solace-mobile-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Test]
    public async Task LoadOrCreate_GeneratesSecretsOnceAndPersistsAtomically()
    {
        var dir = CreateTempDir();
        try
        {
            var first = MobileSettingsStore.LoadOrCreate(dir);

            await Assert.That(first.PostgresPassword.Length).IsEqualTo(24);
            await Assert.That(first.OidcClientSecret.Length).IsEqualTo(32);
            await Assert.That(first.OidcCertPassword.Length).IsEqualTo(24);
            await Assert.That(first.InitialAdminPassword).StartsWith("Solace-");
            await Assert.That(File.Exists(MobileSettingsStore.GetSettingsPath(dir))).IsTrue();
            await Assert.That(File.Exists(MobileSettingsStore.GetSettingsPath(dir) + ".tmp")).IsFalse();

            var second = MobileSettingsStore.LoadOrCreate(dir);
            await Assert.That(second.PostgresPassword).IsEqualTo(first.PostgresPassword);
            await Assert.That(second.OidcClientSecret).IsEqualTo(first.OidcClientSecret);
            await Assert.That(second.InitialAdminPassword).IsEqualTo(first.InitialAdminPassword);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Test]
    public async Task LoadOrCreate_CorruptJson_RecoversWithFreshSettings()
    {
        var dir = CreateTempDir();
        try
        {
            await File.WriteAllTextAsync(MobileSettingsStore.GetSettingsPath(dir), "{not-valid-json");

            var recovered = MobileSettingsStore.LoadOrCreate(dir);

            await Assert.That(recovered.PostgresPassword).IsNotEmpty();
            await Assert.That(recovered.InitialAdminPassword).StartsWith("Solace-");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
