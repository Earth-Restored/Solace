using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MailKit.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;
using Solace.WebPortal.Data;
using Solace.WebPortal.Features.Email;

namespace Solace.WebPortal.Tests;

public sealed class EmailServicesTests
{
    [Test]
    public async Task SmtpEmailService_BuildMimeMessage_SetsRequiredHeadersAndAlignedEnvelope()
    {
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Smtp,
            FromAddress = "noreply@bitcoder.cz.eu.org",
            FromName = "Solace",
            ReplyToAddress = "support@bitcoder.cz.eu.org",
            Smtp = new EmailConfiguration.SmtpSettings
            {
                Host = "host.docker.internal",
                Port = 25,
                Security = SmtpSecurityMode.None,
            },
        };

        var email = new EmailMessage(
            ToEmail: "player@example.com",
            Subject: "Confirm your Solace email",
            HtmlBody: "<p>Hello <b>player</b></p>",
            TextBody: "Hello player");

        using var mimeMessage = SmtpEmailService.BuildMimeMessage(config, email, out var envelopeSender);

        await Assert.That(envelopeSender.Address).IsEqualTo("noreply@bitcoder.cz.eu.org");
        await Assert.That(mimeMessage.From.Mailboxes.Single().Address).IsEqualTo("noreply@bitcoder.cz.eu.org");
        await Assert.That(mimeMessage.From.Mailboxes.Single().Name).IsEqualTo("Solace");
        await Assert.That(mimeMessage.To.Mailboxes.Single().Address).IsEqualTo("player@example.com");
        await Assert.That(mimeMessage.ReplyTo.Mailboxes.Single().Address).IsEqualTo("support@bitcoder.cz.eu.org");
        await Assert.That(mimeMessage.Subject).IsEqualTo("Confirm your Solace email");
        await Assert.That(mimeMessage.MessageId).EndsWith("@bitcoder.cz.eu.org");
        await Assert.That(mimeMessage.HtmlBody).IsEqualTo("<p>Hello <b>player</b></p>");
        await Assert.That(mimeMessage.TextBody).IsEqualTo("Hello player");

        var raw = mimeMessage.ToString();
        await Assert.That(raw).Contains("MIME-Version: 1.0");
        await Assert.That(raw).Contains("Content-Type: multipart/alternative");
        await Assert.That(raw).Contains("Message-Id:");
    }

    [Test]
    public async Task SmtpEmailService_MapSecurityMode_MapsAllModes()
    {
        await Assert.That(SmtpEmailService.MapSecurityMode(SmtpSecurityMode.None)).IsEqualTo(SecureSocketOptions.None);
        await Assert.That(SmtpEmailService.MapSecurityMode(SmtpSecurityMode.StartTls)).IsEqualTo(SecureSocketOptions.StartTls);
        await Assert.That(SmtpEmailService.MapSecurityMode(SmtpSecurityMode.StartTlsWhenAvailable)).IsEqualTo(SecureSocketOptions.StartTlsWhenAvailable);
        await Assert.That(SmtpEmailService.MapSecurityMode(SmtpSecurityMode.SslOnConnect)).IsEqualTo(SecureSocketOptions.SslOnConnect);
        await Assert.That(SmtpEmailService.MapSecurityMode(SmtpSecurityMode.Auto)).IsEqualTo(SecureSocketOptions.Auto);
    }

    [Test]
    public async Task IdentityEmailSender_PreservesHtmlEncodingAndDecodesPlainTextLinks()
    {
        var capture = new CapturingEmailService();
        var renderer = new EmailTemplateRenderer(
            new ConfigurationBuilder().Build(),
            Options.Create(new EmailConfiguration { FromName = "My Server" }),
            NullLogger<EmailTemplateRenderer>.Instance);
        var sender = new IdentityEmailSender(capture, renderer);
        var user = new ApplicationUser { Email = "user@example.com", UserName = "user@example.com" };

        const string encodedLink = "https://solace.example.com/Account/ConfirmEmail?userId=1&amp;code=abc";
        await sender.SendConfirmationLinkAsync(user, "user@example.com", encodedLink);

        await Assert.That(capture.LastMessage).IsNotNull();
        await Assert.That(capture.LastMessage!.Subject).IsEqualTo("Confirm your My Server email");
        await Assert.That(capture.LastMessage.HtmlBody).Contains(encodedLink);
        await Assert.That(capture.LastMessage.TextBody).Contains("https://solace.example.com/Account/ConfirmEmail?userId=1&code=abc");
        await Assert.That(capture.LastMessage.TextBody).DoesNotContain("&amp;");

        const string rawResetLink = "https://solace.example.com/Account/ResetPassword?code=xyz&foo=bar";
        await sender.SendPasswordResetLinkAsync(user, "user@example.com", rawResetLink);

        await Assert.That(capture.LastMessage.Subject).IsEqualTo("Reset your My Server password");
        await Assert.That(capture.LastMessage.HtmlBody).Contains("https://solace.example.com/Account/ResetPassword?code=xyz&amp;foo=bar");
        await Assert.That(capture.LastMessage.TextBody).Contains(rawResetLink);
    }

    [Test]
    public async Task EmailTemplateRenderer_LoadsStaticDataTemplatesAndFallsBackWhenMissing()
    {
        var root = Path.Combine(Path.GetTempPath(), "solace-email-templates-" + Guid.NewGuid().ToString("N"));
        var emailDir = Path.Combine(root, "email");
        Directory.CreateDirectory(emailDir);
        try
        {
            await File.WriteAllTextAsync(
                Path.Combine(emailDir, "subjects.json"),
                """{"ConfirmEmail": "Welcome to {{ServerName}}\r\nInjected"}""");
            await File.WriteAllTextAsync(
                Path.Combine(emailDir, "confirm-email.html"),
                "<h1>{{ServerName}}</h1><a href=\"{{Link}}\">Verify</a>");
            await File.WriteAllTextAsync(
                Path.Combine(emailDir, "confirm-email.txt"),
                "Verify on {{ServerName}}: {{Link}}");

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
                {
                    ["StaticDataPath"] = root,
                })
                .Build();
            var renderer = new EmailTemplateRenderer(
                config,
                Options.Create(new EmailConfiguration { FromName = "Earth & Beyond" }),
                NullLogger<EmailTemplateRenderer>.Instance);

            var confirmMessage = renderer.RenderConfirmationLink("to@example.com", "https://example.com/confirm?a=1&amp;b=2");
            await Assert.That(confirmMessage.Subject).IsEqualTo("Welcome to Earth & Beyond Injected");
            await Assert.That(confirmMessage.Subject).DoesNotContain("\r");
            await Assert.That(confirmMessage.Subject).DoesNotContain("\n");
            await Assert.That(confirmMessage.HtmlBody).IsEqualTo("<h1>Earth &amp; Beyond</h1><a href=\"https://example.com/confirm?a=1&amp;b=2\">Verify</a>");
            await Assert.That(confirmMessage.TextBody).IsEqualTo("Verify on Earth & Beyond: https://example.com/confirm?a=1&b=2");

            // Missing reset-password template files fall back cleanly to built-in defaults
            var resetCodeMessage = renderer.RenderPasswordResetCode("to@example.com", "123<456>");
            await Assert.That(resetCodeMessage.Subject).IsEqualTo("Reset your Earth & Beyond password");
            await Assert.That(resetCodeMessage.HtmlBody).Contains("123&lt;456&gt;");
            await Assert.That(resetCodeMessage.TextBody).Contains("123<456>");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Test]
    public async Task BrevoEmailService_SendsExpectedRequest()
    {
        var handler = new RecordingHttpMessageHandler(HttpStatusCode.Created);
        using var httpClient = new HttpClient(handler);
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Brevo,
            FromAddress = "noreply@example.com",
            FromName = "Solace",
            Brevo = new EmailConfiguration.BrevoSettings { ApiKey = "brevo-secret" },
        };
        var service = new BrevoEmailService(httpClient, Options.Create(config), NullLogger<BrevoEmailService>.Instance);

        await service.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi"));

        await Assert.That(handler.LastRequestUri).IsEqualTo(new Uri("https://api.brevo.com/v3/smtp/email"));
        await Assert.That(handler.LastHeaders["api-key"]).IsEqualTo("brevo-secret");
        await Assert.That(handler.LastHeaders["User-Agent"]).IsEqualTo(EmailServiceCollectionExtensions.UserAgent.ToString());

        var json = JsonNode.Parse(handler.LastBody!)!.AsObject();
        await Assert.That(json["sender"]!["email"]!.GetValue<string>()).IsEqualTo("noreply@example.com");
        await Assert.That(json["to"]![0]!["email"]!.GetValue<string>()).IsEqualTo("to@example.com");
        await Assert.That(json["htmlContent"]!.GetValue<string>()).IsEqualTo("<p>Hi</p>");
        await Assert.That(json["textContent"]!.GetValue<string>()).IsEqualTo("Hi");
    }

    [Test]
    public async Task ResendEmailService_SendsExpectedRequest()
    {
        var handler = new RecordingHttpMessageHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(handler);
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Resend,
            FromAddress = "noreply@example.com",
            FromName = "Solace",
            Resend = new EmailConfiguration.ResendSettings { ApiKey = "re_secret" },
        };
        var service = new ResendEmailService(httpClient, Options.Create(config), NullLogger<ResendEmailService>.Instance);

        await service.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi"));

        await Assert.That(handler.LastRequestUri).IsEqualTo(new Uri("https://api.resend.com/emails"));
        await Assert.That(handler.LastHeaders["Authorization"]).IsEqualTo("Bearer re_secret");
        await Assert.That(handler.LastHeaders["User-Agent"]).IsEqualTo(EmailServiceCollectionExtensions.UserAgent.ToString());

        var json = JsonNode.Parse(handler.LastBody!)!.AsObject();
        await Assert.That(json["to"]![0]!.GetValue<string>()).IsEqualTo("to@example.com");
        await Assert.That(json["html"]!.GetValue<string>()).IsEqualTo("<p>Hi</p>");
        await Assert.That(json["text"]!.GetValue<string>()).IsEqualTo("Hi");
    }

    [Test]
    public async Task MailgunEmailService_RespectsRegionAndSendsBasicAuthForm()
    {
        var handler = new RecordingHttpMessageHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(handler);
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Mailgun,
            FromAddress = "noreply@mg.example.com",
            FromName = "Solace",
            Mailgun = new EmailConfiguration.MailgunSettings
            {
                ApiKey = "mg-secret",
                Domain = "mg.example.com",
                Region = "EU",
            },
        };
        var service = new MailgunEmailService(httpClient, Options.Create(config), NullLogger<MailgunEmailService>.Instance);

        await service.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi"));

        await Assert.That(handler.LastRequestUri).IsEqualTo(new Uri("https://api.eu.mailgun.net/v3/mg.example.com/messages"));
        var expectedAuth = "Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("api:mg-secret"));
        await Assert.That(handler.LastHeaders["Authorization"]).IsEqualTo(expectedAuth);
        await Assert.That(handler.LastHeaders["User-Agent"]).IsEqualTo(EmailServiceCollectionExtensions.UserAgent.ToString());
        await Assert.That(handler.LastBody!).Contains("to=to%40example.com");
        await Assert.That(handler.LastBody!).Contains("subject=Hello");
    }

    [Test]
    public async Task PostmarkEmailService_SendsExpectedRequest()
    {
        var handler = new RecordingHttpMessageHandler(HttpStatusCode.OK);
        using var httpClient = new HttpClient(handler);
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.Postmark,
            FromAddress = "noreply@example.com",
            FromName = "Solace",
            Postmark = new EmailConfiguration.PostmarkSettings
            {
                ServerToken = "pm-secret",
                MessageStream = "outbound",
            },
        };
        var service = new PostmarkEmailService(httpClient, Options.Create(config), NullLogger<PostmarkEmailService>.Instance);

        await service.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi"));

        await Assert.That(handler.LastRequestUri).IsEqualTo(new Uri("https://api.postmarkapp.com/email"));
        await Assert.That(handler.LastHeaders["X-Postmark-Server-Token"]).IsEqualTo("pm-secret");
        await Assert.That(handler.LastHeaders["User-Agent"]).IsEqualTo(EmailServiceCollectionExtensions.UserAgent.ToString());

        var json = JsonNode.Parse(handler.LastBody!)!.AsObject();
        await Assert.That(json["To"]!.GetValue<string>()).IsEqualTo("to@example.com");
        await Assert.That(json["MessageStream"]!.GetValue<string>()).IsEqualTo("outbound");
    }

    [Test]
    public async Task SendGridEmailService_SendsExpectedRequestAndThrowsOnError()
    {
        var okHandler = new RecordingHttpMessageHandler(HttpStatusCode.Accepted);
        using var okClient = new HttpClient(okHandler);
        var config = new EmailConfiguration
        {
            Provider = EmailProvider.SendGrid,
            FromAddress = "noreply@example.com",
            FromName = "Solace",
            SendGrid = new EmailConfiguration.SendGridSettings { ApiKey = "SG.secret" },
        };
        var okService = new SendGridEmailService(okClient, Options.Create(config), NullLogger<SendGridEmailService>.Instance);

        await okService.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi"));

        await Assert.That(okHandler.LastRequestUri).IsEqualTo(new Uri("https://api.sendgrid.com/v3/mail/send"));
        await Assert.That(okHandler.LastHeaders["Authorization"]).IsEqualTo("Bearer SG.secret");
        await Assert.That(okHandler.LastHeaders["User-Agent"]).IsEqualTo(EmailServiceCollectionExtensions.UserAgent.ToString());

        var errorHandler = new RecordingHttpMessageHandler(HttpStatusCode.Unauthorized);
        using var errorClient = new HttpClient(errorHandler);
        var errorService = new SendGridEmailService(errorClient, Options.Create(config), NullLogger<SendGridEmailService>.Instance);

        await Assert.That(async () => await errorService.SendAsync(new EmailMessage("to@example.com", "Hello", "<p>Hi</p>", "Hi")))
            .Throws<HttpRequestException>();
    }

    private sealed class CapturingEmailService : IEmailService
    {
        public bool IsEnabled => true;

        public EmailMessage? LastMessage { get; private set; }

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
        {
            LastMessage = message;
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingHttpMessageHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        public Uri? LastRequestUri { get; private set; }

        public Dictionary<string, string> LastHeaders { get; } = [with(StringComparer.OrdinalIgnoreCase)];

        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastRequestUri = request.RequestUri;
            LastHeaders.Clear();
            foreach (var header in request.Headers)
            {
                LastHeaders[header.Key] = string.Join(", ", header.Value);
            }

            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);

            return new HttpResponseMessage(statusCode)
            {
                Content = new StringContent("{}"),
            };
        }
    }
}
