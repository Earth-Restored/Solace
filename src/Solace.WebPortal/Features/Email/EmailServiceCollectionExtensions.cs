using System.Net.Http.Headers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using Solace.WebPortal.Common.Features.About;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Email;

internal static class EmailServiceCollectionExtensions
{
    internal static readonly ProductInfoHeaderValue UserAgent = CreateUserAgent();
    private static readonly TimeSpan EmailHttpTimeout = TimeSpan.FromSeconds(30);

    private static ProductInfoHeaderValue CreateUserAgent()
    {
        var version = ServerInfo.FromAssembly(typeof(EmailServiceCollectionExtensions).Assembly).Version;
        return ProductInfoHeaderValue.TryParse($"Solace/{version}", out var parsed)
            ? parsed
            : new ProductInfoHeaderValue("Solace", "1.0.0");
    }

    public static EmailRegistrationResult AddSolaceEmail(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var section = configuration.GetSection(EmailConfiguration.SectionName);
        var bound = EmailConfiguration.TryBind(section, out var config, out var configuredProviderName, out var bindError);

        services.AddSingleton(Options.Create(config));
        services.AddSingleton<EmailTemplateRenderer>();

        var configuredProvider = config.Provider;
        var effectiveProvider = configuredProvider;
        string? validationError = bindError;

        if (!bound)
        {
            effectiveProvider = EmailProvider.NoOp;
        }
        else if (configuredProvider is not EmailProvider.NoOp && !config.TryValidate(out validationError))
        {
            effectiveProvider = EmailProvider.NoOp;
        }

        switch (effectiveProvider)
        {
            case EmailProvider.Smtp:
                services.AddSingleton<IEmailService, SmtpEmailService>();
                break;

            case EmailProvider.Brevo:
                AddEmailHttpClient<BrevoEmailService>(services);
                break;

            case EmailProvider.Resend:
                AddEmailHttpClient<ResendEmailService>(services);
                break;

            case EmailProvider.Mailgun:
                AddEmailHttpClient<MailgunEmailService>(services);
                break;

            case EmailProvider.Postmark:
                AddEmailHttpClient<PostmarkEmailService>(services);
                break;

            case EmailProvider.SendGrid:
                AddEmailHttpClient<SendGridEmailService>(services);
                break;

            default:
                services.AddSingleton<IEmailService, NoOpEmailService>();
                break;
        }

        services.AddTransient<IEmailSender<ApplicationUser>, IdentityEmailSender>();

        return new EmailRegistrationResult(configuredProvider, effectiveProvider, validationError, configuredProviderName);
    }

    private static void AddEmailHttpClient<TService>(IServiceCollection services)
        where TService : class, IEmailService
    {
        var httpBuilder = services.AddHttpClient<IEmailService, TService>(client =>
        {
            client.Timeout = EmailHttpTimeout;
        });

#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers is experimental in Microsoft.Extensions.Http.Resilience
        httpBuilder.RemoveAllResilienceHandlers();
#pragma warning restore EXTEXP0001
    }
}
