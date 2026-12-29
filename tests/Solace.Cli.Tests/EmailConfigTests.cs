using Solace.Cli.Commands;
using Solace.Cli.Services;

namespace Solace.Cli.Tests;

public sealed class EmailConfigTests
{
    [Test]
    public async Task IsValidEmailAddress_ValidatesBasicAddresses()
    {
        await Assert.That(ConfigMenu.IsValidEmailAddress("noreply@bitcoder.cz.eu.org")).IsTrue();
        await Assert.That(ConfigMenu.IsValidEmailAddress("user+tag@example.com")).IsTrue();
        await Assert.That(ConfigMenu.IsValidEmailAddress("")).IsFalse();
        await Assert.That(ConfigMenu.IsValidEmailAddress("not-an-email")).IsFalse();
        await Assert.That(ConfigMenu.IsValidEmailAddress("user@localhost")).IsFalse();
        await Assert.That(ConfigMenu.IsValidEmailAddress("user @example.com")).IsFalse();
    }

    [Test]
    public async Task FormatEmailOptionChoice_ReflectsProviderAndCompleteness()
    {
        var dir = Path.Combine(Path.GetTempPath(), "solace-email-config-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var env = await EnvFile.LoadOrCreateAsync(Path.Combine(dir, ".env"));

            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("Disabled");

            env.Set("WEBPORTAL_EMAIL_PROVIDER", "Smtp");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");

            env.Set("WEBPORTAL_EMAIL_FROMADDRESS", "noreply@bitcoder.cz.eu.org");
            env.Set("WEBPORTAL_EMAIL_SMTP_HOST", "host.docker.internal");
            env.Set("WEBPORTAL_EMAIL_SMTP_PORT", "25");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("SMTP - host.docker.internal:25");

            env.Set("WEBPORTAL_EMAIL_PROVIDER", "Brevo");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");

            env.Set("WEBPORTAL_EMAIL_BREVO_APIKEY", "xkeysib-123");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("Brevo");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).DoesNotContain("incomplete");

            env.Set("WEBPORTAL_EMAIL_PROVIDER", "Mailgun");
            env.Set("WEBPORTAL_EMAIL_MAILGUN_APIKEY", "mg-key");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_MAILGUN_DOMAIN", "mg.example.com");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("Mailgun");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).DoesNotContain("incomplete");

            env.Set("WEBPORTAL_EMAIL_MAILGUN_REGION", "APAC");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_MAILGUN_REGION", "EU");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).DoesNotContain("incomplete");

            env.Set("WEBPORTAL_EMAIL_REPLYTOADDRESS", "not-an-email");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_REPLYTOADDRESS", "");

            env.Set("WEBPORTAL_EMAIL_PROVIDER", "Smtp");
            env.Set("WEBPORTAL_EMAIL_SMTP_PORT", "abc");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_SMTP_PORT", "587");
            env.Set("WEBPORTAL_EMAIL_SMTP_SECURITY", "TLS");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_SMTP_SECURITY", "StartTls");
            env.Set("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM", "invalid");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).Contains("incomplete configuration");
            env.Set("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM", "");
            await Assert.That(ConfigMenu.FormatEmailOptionChoice(env)).DoesNotContain("incomplete");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
