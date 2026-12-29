using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using MimeKit;

namespace Solace.WebPortal.Features.Email;

public sealed class EmailConfiguration
{
    public const string SectionName = "Email";

    public EmailProvider Provider { get; set; } = EmailProvider.NoOp;

    public string? FromAddress { get; set; }

    public string FromName { get; set; } = "Solace";

    public string? ReplyToAddress { get; set; }

    public SmtpSettings Smtp { get; set; } = new();

    public BrevoSettings Brevo { get; set; } = new();

    public ResendSettings Resend { get; set; } = new();

    public MailgunSettings Mailgun { get; set; } = new();

    public PostmarkSettings Postmark { get; set; } = new();

    public SendGridSettings SendGrid { get; set; } = new();

    public string FormatFromHeader()
    {
        var address = FromAddress?.Trim() ?? string.Empty;
        var name = FromName?.Trim();
        return string.IsNullOrEmpty(name)
            ? address
            : new MailboxAddress(name, address).ToString();
    }

    public bool TryValidate([NotNullWhen(false)] out string? error)
    {
        if (Provider is EmailProvider.NoOp)
        {
            error = null;
            return true;
        }

        if (string.IsNullOrWhiteSpace(FromAddress) || !IsValidEmailAddress(FromAddress))
        {
            error = "Email:FromAddress must be a valid email address.";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(ReplyToAddress) && !IsValidEmailAddress(ReplyToAddress))
        {
            error = "Email:ReplyToAddress must be a valid email address when specified.";
            return false;
        }

        switch (Provider)
        {
            case EmailProvider.Smtp:
                if (string.IsNullOrWhiteSpace(Smtp.Host))
                {
                    error = "Email:Smtp:Host is required for the Smtp provider.";
                    return false;
                }

                if (Smtp.Port is < 1 or > 65535)
                {
                    error = "Email:Smtp:Port must be between 1 and 65535.";
                    return false;
                }

                if (!Enum.IsDefined(Smtp.Security))
                {
                    error = $"Email:Smtp:Security value '{Smtp.Security}' is not supported.";
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(Smtp.EnvelopeFrom) && !IsValidEmailAddress(Smtp.EnvelopeFrom))
                {
                    error = "Email:Smtp:EnvelopeFrom must be a valid email address when specified.";
                    return false;
                }

                if (Smtp.TimeoutSeconds < 1)
                {
                    error = "Email:Smtp:TimeoutSeconds must be at least 1.";
                    return false;
                }

                break;

            case EmailProvider.Brevo:
                if (string.IsNullOrWhiteSpace(Brevo.ApiKey))
                {
                    error = "Email:Brevo:ApiKey is required for the Brevo provider.";
                    return false;
                }

                break;

            case EmailProvider.Resend:
                if (string.IsNullOrWhiteSpace(Resend.ApiKey))
                {
                    error = "Email:Resend:ApiKey is required for the Resend provider.";
                    return false;
                }

                break;

            case EmailProvider.Mailgun:
                if (string.IsNullOrWhiteSpace(Mailgun.ApiKey))
                {
                    error = "Email:Mailgun:ApiKey is required for the Mailgun provider.";
                    return false;
                }

                if (string.IsNullOrWhiteSpace(Mailgun.Domain))
                {
                    error = "Email:Mailgun:Domain is required for the Mailgun provider.";
                    return false;
                }

                var region = Mailgun.Region?.Trim();
                if (!string.IsNullOrEmpty(region) &&
                    !string.Equals(region, "US", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(region, "EU", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Email:Mailgun:Region must be 'US' or 'EU'.";
                    return false;
                }

                break;

            case EmailProvider.Postmark:
                if (string.IsNullOrWhiteSpace(Postmark.ServerToken))
                {
                    error = "Email:Postmark:ServerToken is required for the Postmark provider.";
                    return false;
                }

                break;

            case EmailProvider.SendGrid:
                if (string.IsNullOrWhiteSpace(SendGrid.ApiKey))
                {
                    error = "Email:SendGrid:ApiKey is required for the SendGrid provider.";
                    return false;
                }

                break;

            default:
                error = $"Unsupported email provider '{Provider}'.";
                return false;
        }

        error = null;
        return true;
    }

    internal static bool TryBind(
        IConfigurationSection section,
        out EmailConfiguration config,
        out string? configuredProviderName,
        out string? bindError)
    {
        ArgumentNullException.ThrowIfNull(section);

        config = new EmailConfiguration();
        bindError = null;

        var rawProvider = section["Provider"]?.Trim();
        configuredProviderName = string.IsNullOrEmpty(rawProvider) ? nameof(EmailProvider.NoOp) : rawProvider;

        if (!string.IsNullOrEmpty(rawProvider))
        {
            if (!Enum.TryParse<EmailProvider>(rawProvider, ignoreCase: true, out var provider) || !Enum.IsDefined(provider))
            {
                bindError = $"Email:Provider value '{rawProvider}' is not supported.";
                return false;
            }

            config.Provider = provider;
        }

        if (section["FromAddress"] is { } fromAddress)
        {
            config.FromAddress = fromAddress;
        }

        if (section["FromName"] is { } fromName)
        {
            config.FromName = fromName;
        }

        if (section["ReplyToAddress"] is { } replyToAddress)
        {
            config.ReplyToAddress = replyToAddress;
        }

        var smtpSection = section.GetSection("Smtp");
        if (smtpSection["Host"] is { } smtpHost)
        {
            config.Smtp.Host = smtpHost;
        }

        var rawPort = smtpSection["Port"]?.Trim();
        if (!string.IsNullOrEmpty(rawPort))
        {
            if (!int.TryParse(rawPort, NumberStyles.Integer, CultureInfo.InvariantCulture, out var port))
            {
                if (config.Provider is EmailProvider.Smtp)
                {
                    bindError = $"Email:Smtp:Port value '{rawPort}' must be an integer between 1 and 65535.";
                    return false;
                }
            }
            else
            {
                config.Smtp.Port = port;
            }
        }

        var rawSecurity = smtpSection["Security"]?.Trim();
        if (!string.IsNullOrEmpty(rawSecurity))
        {
            if (!Enum.TryParse<SmtpSecurityMode>(rawSecurity, ignoreCase: true, out var security) || !Enum.IsDefined(security))
            {
                if (config.Provider is EmailProvider.Smtp)
                {
                    bindError = $"Email:Smtp:Security value '{rawSecurity}' is not supported.";
                    return false;
                }
            }
            else
            {
                config.Smtp.Security = security;
            }
        }

        if (smtpSection["Username"] is { } smtpUsername)
        {
            config.Smtp.Username = smtpUsername;
        }

        if (smtpSection["Password"] is { } smtpPassword)
        {
            config.Smtp.Password = smtpPassword;
        }

        if (smtpSection["EnvelopeFrom"] is { } smtpEnvelopeFrom)
        {
            config.Smtp.EnvelopeFrom = smtpEnvelopeFrom;
        }

        if (smtpSection["LocalDomain"] is { } smtpLocalDomain)
        {
            config.Smtp.LocalDomain = smtpLocalDomain;
        }

        var rawTimeout = smtpSection["TimeoutSeconds"]?.Trim();
        if (!string.IsNullOrEmpty(rawTimeout))
        {
            if (!int.TryParse(rawTimeout, NumberStyles.Integer, CultureInfo.InvariantCulture, out var timeoutSeconds))
            {
                if (config.Provider is EmailProvider.Smtp)
                {
                    bindError = $"Email:Smtp:TimeoutSeconds value '{rawTimeout}' must be a valid integer.";
                    return false;
                }
            }
            else
            {
                config.Smtp.TimeoutSeconds = timeoutSeconds;
            }
        }

        if (section["Brevo:ApiKey"] is { } brevoApiKey)
        {
            config.Brevo.ApiKey = brevoApiKey;
        }

        if (section["Resend:ApiKey"] is { } resendApiKey)
        {
            config.Resend.ApiKey = resendApiKey;
        }

        if (section["Mailgun:ApiKey"] is { } mailgunApiKey)
        {
            config.Mailgun.ApiKey = mailgunApiKey;
        }

        if (section["Mailgun:Domain"] is { } mailgunDomain)
        {
            config.Mailgun.Domain = mailgunDomain;
        }

        if (section["Mailgun:Region"] is { } mailgunRegion)
        {
            config.Mailgun.Region = mailgunRegion;
        }

        if (section["Postmark:ServerToken"] is { } postmarkServerToken)
        {
            config.Postmark.ServerToken = postmarkServerToken;
        }

        if (section["Postmark:MessageStream"] is { } postmarkMessageStream)
        {
            config.Postmark.MessageStream = postmarkMessageStream;
        }

        if (section["SendGrid:ApiKey"] is { } sendGridApiKey)
        {
            config.SendGrid.ApiKey = sendGridApiKey;
        }

        return true;
    }

    internal static bool IsValidEmailAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsWhiteSpace) ||
            trimmed.Contains('<', StringComparison.Ordinal) ||
            trimmed.Contains('>', StringComparison.Ordinal))
        {
            return false;
        }

        if (!MailboxAddress.TryParse(trimmed, out var mailbox))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(mailbox.Name) ||
            !string.Equals(mailbox.Address, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var atIndex = mailbox.Address.IndexOf('@', StringComparison.Ordinal);
        return atIndex > 0 && atIndex < mailbox.Address.Length - 1;
    }

    public sealed class SmtpSettings
    {
        public string? Host { get; set; }

        public int Port { get; set; } = 587;

        public SmtpSecurityMode Security { get; set; } = SmtpSecurityMode.Auto;

        public string? Username { get; set; }

        public string? Password { get; set; }

        public string? EnvelopeFrom { get; set; }

        public string? LocalDomain { get; set; }

        public int TimeoutSeconds { get; set; } = 15;
    }

    public sealed class BrevoSettings
    {
        public string? ApiKey { get; set; }
    }

    public sealed class ResendSettings
    {
        public string? ApiKey { get; set; }
    }

    public sealed class MailgunSettings
    {
        public string? ApiKey { get; set; }

        public string? Domain { get; set; }

        public string Region { get; set; } = "US";
    }

    public sealed class PostmarkSettings
    {
        public string? ServerToken { get; set; }

        public string MessageStream { get; set; } = "outbound";
    }

    public sealed class SendGridSettings
    {
        public string? ApiKey { get; set; }
    }
}
