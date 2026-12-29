using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Solace.WebPortal.Features.Email;

namespace Solace.WebPortal.Tests;

public sealed class EmailConfigurationTests
{
    [Test]
    public async Task NoOpProvider_IsValidAndDisabled()
    {
        var config = new EmailConfiguration { Provider = EmailProvider.NoOp };

        await Assert.That(config.TryValidate(out var error)).IsTrue();
        await Assert.That(error).IsNull();

        var services = new ServiceCollection();
        var registration = services.AddSolaceEmail(new ConfigurationBuilder().Build());

        await Assert.That(registration.IsEnabled).IsFalse();
        await Assert.That(registration.EffectiveProvider).IsEqualTo(EmailProvider.NoOp);
        await Assert.That(registration.ValidationError).IsNull();

        await using var sp = services.BuildServiceProvider();
        var emailService = sp.GetRequiredService<IEmailService>();
        await Assert.That(emailService.IsEnabled).IsFalse();
    }

    [Test]
    public async Task SmtpProvider_ValidLoopbackVpsConfig_PassesValidation()
    {
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Smtp,
            FromAddress = "noreply@bitcoder.cz.eu.org",
            FromName = "Solace",
            Smtp = new EmailConfiguration.SmtpSettings
            {
                Host = "host.docker.internal",
                Port = 25,
                Security = SmtpSecurityMode.None,
                EnvelopeFrom = "noreply@bitcoder.cz.eu.org",
                LocalDomain = "mail.bitcoder.cz.eu.org",
            },
        };

        await Assert.That(config.TryValidate(out var error)).IsTrue();
        await Assert.That(error).IsNull();
    }

    [Test]
    public async Task InvalidConfigurations_FailValidationAndFallbackToNoOp()
    {
        var missingFrom = new EmailConfiguration
        {
            Provider = EmailProvider.Smtp,
            Smtp = new EmailConfiguration.SmtpSettings { Host = "localhost", Port = 25 },
        };
        await Assert.That(missingFrom.TryValidate(out var missingFromError)).IsFalse();
        await Assert.That(missingFromError).IsNotNull();

        var invalidPort = new EmailConfiguration
        {
            Provider = EmailProvider.Smtp,
            FromAddress = "noreply@example.com",
            Smtp = new EmailConfiguration.SmtpSettings { Host = "localhost", Port = 70000 },
        };
        await Assert.That(invalidPort.TryValidate(out _)).IsFalse();

        var invalidMailgunRegion = new EmailConfiguration
        {
            Provider = EmailProvider.Mailgun,
            FromAddress = "noreply@example.com",
            Mailgun = new EmailConfiguration.MailgunSettings
            {
                ApiKey = "key",
                Domain = "mg.example.com",
                Region = "APAC",
            },
        };
        await Assert.That(invalidMailgunRegion.TryValidate(out _)).IsFalse();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Brevo",
                ["Email:FromAddress"] = "noreply@example.com",
                // Missing Email:Brevo:ApiKey
            })
            .Build();

        var services = new ServiceCollection();
        var registration = services.AddSolaceEmail(configuration);

        await Assert.That(registration.ConfiguredProvider).IsEqualTo(EmailProvider.Brevo);
        await Assert.That(registration.EffectiveProvider).IsEqualTo(EmailProvider.NoOp);
        await Assert.That(registration.IsEnabled).IsFalse();
        await Assert.That(registration.ValidationError).IsNotNull();
    }

    [Test]
    public async Task DisplayNameInEmailAddress_IsRejectedByValidation()
    {
        var displayNameFrom = new EmailConfiguration
        {
            Provider = EmailProvider.Brevo,
            FromAddress = "Solace <noreply@example.com>",
            Brevo = new EmailConfiguration.BrevoSettings { ApiKey = "xkeysib-test" },
        };

        await Assert.That(displayNameFrom.TryValidate(out var error)).IsFalse();
        await Assert.That(error).IsNotNull();
        await Assert.That(EmailConfiguration.IsValidEmailAddress("Solace <noreply@example.com>")).IsFalse();
        await Assert.That(EmailConfiguration.IsValidEmailAddress("noreply@example.com")).IsTrue();
    }

    [Test]
    public async Task MalformedConfigurationValues_FallbackToNoOpWithoutThrowing()
    {
        Dictionary<string, string?>[] malformedConfigs =
        [
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "UnknownProvider",
                ["Email:FromAddress"] = "noreply@example.com",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Smtp",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Smtp:Host"] = "smtp.example.com",
                ["Email:Smtp:Port"] = "not-a-port",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Smtp",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Smtp:Host"] = "smtp.example.com",
                ["Email:Smtp:Security"] = "TLS",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Smtp",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Smtp:Host"] = "smtp.example.com",
                ["Email:Smtp:Security"] = "99",
            },
        ];

        foreach (var dict in malformedConfigs)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var registration = services.AddSolaceEmail(new ConfigurationBuilder().AddInMemoryCollection(dict).Build());

            await Assert.That(registration.IsEnabled).IsFalse();
            await Assert.That(registration.EffectiveProvider).IsEqualTo(EmailProvider.NoOp);
            await Assert.That(registration.ValidationError).IsNotNull();

            await using var sp = services.BuildServiceProvider();
            var emailService = sp.GetRequiredService<IEmailService>();
            await Assert.That(emailService.IsEnabled).IsFalse();
        }
    }

    [Test]
    public async Task ApiProviders_ValidConfigs_RegisterEnabledService()
    {
        Dictionary<string, string?>[] configs =
        [
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Brevo",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Brevo:ApiKey"] = "xkeysib-test",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Resend",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Resend:ApiKey"] = "re_test",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Mailgun",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Mailgun:ApiKey"] = "mg-key",
                ["Email:Mailgun:Domain"] = "mg.example.com",
                ["Email:Mailgun:Region"] = "EU",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "Postmark",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:Postmark:ServerToken"] = "pm-token",
            },
            new(StringComparer.Ordinal)
            {
                ["Email:Provider"] = "SendGrid",
                ["Email:FromAddress"] = "noreply@example.com",
                ["Email:SendGrid:ApiKey"] = "SG.test",
            },
        ];

        foreach (var dict in configs)
        {
            var services = new ServiceCollection();
            services.AddLogging();
            var registration = services.AddSolaceEmail(new ConfigurationBuilder().AddInMemoryCollection(dict).Build());

            await Assert.That(registration.IsEnabled).IsTrue();
            await Assert.That(registration.ValidationError).IsNull();

            await using var sp = services.BuildServiceProvider();
            var emailService = sp.GetRequiredService<IEmailService>();
            await Assert.That(emailService.IsEnabled).IsTrue();
        }
    }
}
