using System.Globalization;
using Solace.Cli.Services;
using Spectre.Console;

namespace Solace.Cli.Commands;

internal static partial class ConfigMenu
{
    private const string DefaultEmailProvider = "NoOp";
    private const string DefaultEmailFromName = "Solace";
    private const int DefaultSmtpPort = 587;
    private const string DefaultSmtpSecurity = "Auto";
    private const string DefaultMailgunRegion = "US";
    private const string DefaultPostmarkMessageStream = "outbound";

    private enum EmailMenuChoice
    {
        Disabled,
        SmtpLocalRelay,
        SmtpCustom,
        Brevo,
        Resend,
        Mailgun,
        Postmark,
        SendGrid,
        SendTestEmail,
        Cancel,
    }

    internal static string FormatEmailOptionChoice(EnvFile env)
    {
        var provider = env.GetOrDefault("WEBPORTAL_EMAIL_PROVIDER", DefaultEmailProvider)!;
        if (string.Equals(provider, DefaultEmailProvider, StringComparison.OrdinalIgnoreCase))
        {
            return "Email [grey](Disabled)[/]";
        }

        var isComplete = IsEmailConfigurationComplete(env, provider);
        if (!isComplete)
        {
            return $"Email [yellow]({Markup.Escape(provider)} - incomplete configuration)[/]";
        }

        if (string.Equals(provider, "Smtp", StringComparison.OrdinalIgnoreCase))
        {
            var host = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_HOST") ?? "";
            var port = ParseInt(env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_PORT"), DefaultSmtpPort);
            return string.Create(CultureInfo.InvariantCulture, $"Email [grey](SMTP - {Markup.Escape(host)}:{port})[/]");
        }

        return $"Email [grey]({Markup.Escape(provider)})[/]";
    }

    private static readonly string[] ValidSmtpSecurityModes =
    [
        "Auto",
        "None",
        "StartTls",
        "StartTlsWhenAvailable",
        "SslOnConnect",
    ];

    internal static bool IsEmailConfigurationComplete(EnvFile env, string provider)
    {
        if (string.Equals(provider, DefaultEmailProvider, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!IsValidEmailAddress(env.GetOrDefault("WEBPORTAL_EMAIL_FROMADDRESS")))
        {
            return false;
        }

        var replyTo = env.GetOrDefault("WEBPORTAL_EMAIL_REPLYTOADDRESS");
        if (!string.IsNullOrWhiteSpace(replyTo) && !IsValidEmailAddress(replyTo))
        {
            return false;
        }

        if (string.Equals(provider, "Smtp", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_HOST")))
            {
                return false;
            }

            var rawPort = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_PORT");
            if (!string.IsNullOrWhiteSpace(rawPort) &&
                (!int.TryParse(rawPort.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535))
            {
                return false;
            }

            var rawSecurity = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_SECURITY");
            if (!string.IsNullOrWhiteSpace(rawSecurity) &&
                !ValidSmtpSecurityModes.Contains(rawSecurity.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                return false;
            }

            var envelopeFrom = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM");
            if (!string.IsNullOrWhiteSpace(envelopeFrom) && !IsValidEmailAddress(envelopeFrom))
            {
                return false;
            }

            return true;
        }

        if (string.Equals(provider, "Brevo", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_BREVO_APIKEY"));
        }

        if (string.Equals(provider, "Resend", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_RESEND_APIKEY"));
        }

        if (string.Equals(provider, "Mailgun", StringComparison.OrdinalIgnoreCase))
        {
            var region = env.GetOrDefault("WEBPORTAL_EMAIL_MAILGUN_REGION");
            var validRegion = string.IsNullOrWhiteSpace(region) ||
                string.Equals(region.Trim(), "US", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(region.Trim(), "EU", StringComparison.OrdinalIgnoreCase);

            return validRegion &&
                   !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_MAILGUN_APIKEY")) &&
                   !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_MAILGUN_DOMAIN"));
        }

        if (string.Equals(provider, "Postmark", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_POSTMARK_SERVERTOKEN"));
        }

        return string.Equals(provider, "SendGrid", StringComparison.OrdinalIgnoreCase) &&
               !string.IsNullOrWhiteSpace(env.GetOrDefault("WEBPORTAL_EMAIL_SENDGRID_APIKEY"));
    }

    internal static bool IsValidEmailAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        var atIndex = trimmed.IndexOf('@', StringComparison.Ordinal);
        if (atIndex <= 0 || atIndex != trimmed.LastIndexOf('@') || atIndex == trimmed.Length - 1)
        {
            return false;
        }

        var domain = trimmed[(atIndex + 1)..];
        return domain.Contains('.', StringComparison.Ordinal) &&
               !domain.StartsWith('.') &&
               !domain.EndsWith('.');
    }

    private static bool IsLocalRelayHost(string? host)
        => !string.IsNullOrWhiteSpace(host) &&
           (string.Equals(host.Trim(), "host.docker.internal", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(host.Trim(), "127.0.0.1", StringComparison.Ordinal) ||
            string.Equals(host.Trim(), "172.17.0.1", StringComparison.Ordinal) ||
            string.Equals(host.Trim(), "localhost", StringComparison.OrdinalIgnoreCase));

    private static async Task<(bool Saved, bool WebPortalRecreated)> ConfigureEmailAsync(
        string workingDirectory,
        EnvFile env,
        string envPath,
        bool hasPendingWebPortalChanges,
        CancellationToken cancellationToken)
    {
        var currentProvider = env.GetOrDefault("WEBPORTAL_EMAIL_PROVIDER", DefaultEmailProvider)!;
        var currentSmtpHost = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_HOST") ?? "";
        var currentSmtpPort = ParseInt(env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_PORT"), DefaultSmtpPort);
        var currentSmtpUser = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_USERNAME");
        var isLocalSmtp = string.Equals(currentProvider, "Smtp", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(currentSmtpUser) &&
            currentSmtpPort is 25 &&
            IsLocalRelayHost(currentSmtpHost);
        var isEnabled = !string.Equals(currentProvider, DefaultEmailProvider, StringComparison.OrdinalIgnoreCase);

        static string TagCurrent(string label, bool isCurrent)
        {
            return isCurrent ? $"{label} [green](current)[/]" : label;
        }

        List<EmailMenuChoice> choices =
        [
            EmailMenuChoice.Disabled,
            EmailMenuChoice.SmtpLocalRelay,
            EmailMenuChoice.SmtpCustom,
            EmailMenuChoice.Brevo,
            EmailMenuChoice.Resend,
            EmailMenuChoice.Mailgun,
            EmailMenuChoice.Postmark,
            EmailMenuChoice.SendGrid,
        ];

        if (isEnabled)
        {
            choices.Add(EmailMenuChoice.SendTestEmail);
        }

        choices.Add(EmailMenuChoice.Cancel);

        var choice = AnsiConsole.Prompt(
            new SelectionPrompt<EmailMenuChoice>()
                .Title("Select [bold cyan]Email provider[/]:")
                .PageSize(12)
                .UseConverter(option => option switch
                {
                    EmailMenuChoice.Disabled => TagCurrent("Disabled (NoOp - no email verification)", !isEnabled),
                    EmailMenuChoice.SmtpLocalRelay => TagCurrent("SMTP - Local / Host Relay (e.g. Postfix on host.docker.internal:25)", isLocalSmtp),
                    EmailMenuChoice.SmtpCustom => TagCurrent("SMTP - Custom Server (Gmail, Fastmail, etc.)", string.Equals(currentProvider, "Smtp", StringComparison.OrdinalIgnoreCase) && !isLocalSmtp),
                    EmailMenuChoice.Brevo => TagCurrent("Brevo [grey](Free tier: 300/day)[/]", string.Equals(currentProvider, "Brevo", StringComparison.OrdinalIgnoreCase)),
                    EmailMenuChoice.Resend => TagCurrent("Resend [grey](Free tier: 3,000/mo, 100/day)[/]", string.Equals(currentProvider, "Resend", StringComparison.OrdinalIgnoreCase)),
                    EmailMenuChoice.Mailgun => TagCurrent("Mailgun [grey](Free tier: 100/day)[/]", string.Equals(currentProvider, "Mailgun", StringComparison.OrdinalIgnoreCase)),
                    EmailMenuChoice.Postmark => TagCurrent("Postmark [grey](Free developer tier: 100/mo)[/]", string.Equals(currentProvider, "Postmark", StringComparison.OrdinalIgnoreCase)),
                    EmailMenuChoice.SendGrid => TagCurrent("SendGrid [grey](60-day free trial)[/]", string.Equals(currentProvider, "SendGrid", StringComparison.OrdinalIgnoreCase)),
                    EmailMenuChoice.SendTestEmail => "[cyan]Send test email...[/]",
                    EmailMenuChoice.Cancel => "Cancel",
                    _ => option.ToString(),
                })
                .AddChoices(choices));

        if (choice is EmailMenuChoice.Cancel)
        {
            return (false, false);
        }

        if (choice is EmailMenuChoice.SendTestEmail)
        {
            var recreated = await SendTestEmailAsync(workingDirectory, hasPendingWebPortalChanges, cancellationToken);
            return (false, recreated);
        }

        var updated = choice switch
        {
            EmailMenuChoice.Disabled => ConfigureEmailDisabled(env),
            EmailMenuChoice.SmtpLocalRelay => ConfigureSmtpLocalRelay(env),
            EmailMenuChoice.SmtpCustom => ConfigureSmtpCustom(env),
            EmailMenuChoice.Brevo => ConfigureApiKeyProvider(
                env,
                providerName: "Brevo",
                apiKeyEnvVar: "WEBPORTAL_EMAIL_BREVO_APIKEY",
                secretLabel: "Brevo API Key",
                helpText: "Get your API key from Brevo -> SMTP & API -> API Keys (free tier: 300 emails/day)."),
            EmailMenuChoice.Resend => ConfigureApiKeyProvider(
                env,
                providerName: "Resend",
                apiKeyEnvVar: "WEBPORTAL_EMAIL_RESEND_APIKEY",
                secretLabel: "Resend API Key",
                helpText: "Get your API key from https://resend.com/api-keys (free tier: 3,000 emails/month, 100/day)."),
            EmailMenuChoice.Mailgun => ConfigureMailgun(env),
            EmailMenuChoice.Postmark => ConfigurePostmark(env),
            EmailMenuChoice.SendGrid => ConfigureApiKeyProvider(
                env,
                providerName: "SendGrid",
                apiKeyEnvVar: "WEBPORTAL_EMAIL_SENDGRID_APIKEY",
                secretLabel: "SendGrid API Key",
                helpText: "Get your API key from SendGrid -> Settings -> API Keys (60-day free trial; requires verified sender)."),
            _ => false,
        };

        if (!updated)
        {
            return (false, false);
        }

        await env.SaveAsync(envPath, cancellationToken);
        AnsiConsole.MarkupLine("[green]Saved configuration.[/]");
        return (true, false);
    }

    private static bool ConfigureEmailDisabled(EnvFile env)
    {
        env.Set("WEBPORTAL_EMAIL_PROVIDER", DefaultEmailProvider);
        AnsiConsole.MarkupLine("[grey]Email sending disabled. New accounts will be signed in immediately without email confirmation.[/]");
        return true;
    }

    private static bool ConfigureSmtpLocalRelay(EnvFile env)
    {
        AnsiConsole.MarkupLine("[grey]Connects to a local MTA on the Docker host (e.g. Postfix) without SMTP authentication or TLS.[/]");

        var existingHost = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_HOST");
        var wasLocalRelay = IsLocalRelayHost(existingHost);
        var defaultHost = wasLocalRelay ? existingHost!.Trim() : "host.docker.internal";

        var host = AnsiConsole.Prompt(
            new TextPrompt<string>("SMTP [bold green]Host[/]:")
                .DefaultValue(defaultHost)
                .Validate(value => !string.IsNullOrWhiteSpace(value)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Host cannot be empty.[/]"))).Trim();

        var existingPort = ParseInt(env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_PORT"), 25);
        var defaultPort = wasLocalRelay && existingPort is >= 1 and <= 65535 ? existingPort : 25;
        var port = AnsiConsole.Prompt(
            new TextPrompt<int>("SMTP [bold green]Port[/]:")
                .DefaultValue(defaultPort)
                .Validate(value => value is >= 1 and <= 65535
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Port must be between 1 and 65535.[/]")));

        PromptCommonEmailFields(env, out _);

        var existingEnvelopeFrom = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM") ?? "";
        var envelopeFrom = PromptOptionalEmail(
            "SMTP [bold green]Envelope From (MAIL FROM)[/]",
            existingEnvelopeFrom,
            emptyHint: "optional, matches From Address");

        var existingLocalDomain = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_LOCALDOMAIN") ?? "";
        var localDomain = PromptOptionalText(
            "SMTP [bold green]EHLO Local Domain[/]",
            existingLocalDomain,
            emptyHint: "optional, e.g. mail.example.com");

        env.Set("WEBPORTAL_EMAIL_PROVIDER", "Smtp");
        env.Set("WEBPORTAL_EMAIL_SMTP_HOST", host);
        env.Set("WEBPORTAL_EMAIL_SMTP_PORT", port.ToString(CultureInfo.InvariantCulture));
        env.Set("WEBPORTAL_EMAIL_SMTP_SECURITY", "None");
        env.Set("WEBPORTAL_EMAIL_SMTP_USERNAME", "");
        env.Set("WEBPORTAL_EMAIL_SMTP_PASSWORD", "");
        env.Set("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM", envelopeFrom);
        env.Set("WEBPORTAL_EMAIL_SMTP_LOCALDOMAIN", localDomain);

        AnsiConsole.WriteLine();
        AnsiConsole.Write(new Panel(
            "[bold]Host Postfix reminder (Linux Docker bridge):[/]\n" +
            "- Listen on loopback + Docker bridge only (never public IP): [cyan]inet_interfaces = 127.0.0.1, 172.17.0.1[/]\n" +
            "- Trust Docker bridge subnet in Postfix: [cyan]mynetworks = 127.0.0.0/8, 172.16.0.0/12[/]\n" +
            "- If using OpenDKIM, add [cyan]172.16.0.0/12[/] to [cyan]InternalHosts[/] / [cyan]TrustedHosts[/] so Docker mail is DKIM-signed.")
        {
            Header = new PanelHeader("[bold yellow] Host Relay Notes [/]"),
            Border = BoxBorder.Rounded,
        });

        return true;
    }

    private static bool ConfigureSmtpCustom(EnvFile env)
    {
        var existingHost = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_HOST");
        var hostPrompt = new TextPrompt<string>("SMTP [bold green]Host[/] (e.g. smtp.gmail.com):")
            .Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Host cannot be empty.[/]"));
        if (!string.IsNullOrWhiteSpace(existingHost))
        {
            hostPrompt.DefaultValue(existingHost);
        }

        var host = AnsiConsole.Prompt(hostPrompt).Trim();

        var existingPort = ParseInt(env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_PORT"), DefaultSmtpPort);
        var port = AnsiConsole.Prompt(
            new TextPrompt<int>("SMTP [bold green]Port[/] (587 for STARTTLS, 465 for SSL, 25 for plain):")
                .DefaultValue(existingPort is >= 1 and <= 65535 ? existingPort : DefaultSmtpPort)
                .Validate(value => value is >= 1 and <= 65535
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Port must be between 1 and 65535.[/]")));

        var currentSecurity = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_SECURITY", DefaultSmtpSecurity)!;
        var securityChoice = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title($"Select SMTP [bold cyan]Security / TLS mode[/] [grey](current: {Markup.Escape(currentSecurity)})[/]:")
                .AddChoices("StartTls", "SslOnConnect", "Auto", "StartTlsWhenAvailable", "None"));

        var existingUser = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_USERNAME") ?? "";
        var username = PromptOptionalText(
            "SMTP [bold green]Username[/]",
            existingUser,
            emptyHint: "optional, leave empty for unauthenticated SMTP");

        string? password = null;
        if (!string.IsNullOrWhiteSpace(username))
        {
            password = PromptSecret(env, "WEBPORTAL_EMAIL_SMTP_PASSWORD", "SMTP Password", trim: false);
        }

        PromptCommonEmailFields(env, out _);

        var existingEnvelopeFrom = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM") ?? "";
        var envelopeFrom = PromptOptionalEmail(
            "SMTP [bold green]Envelope From (MAIL FROM)[/]",
            existingEnvelopeFrom,
            emptyHint: "optional, matches From Address");

        var existingLocalDomain = env.GetOrDefault("WEBPORTAL_EMAIL_SMTP_LOCALDOMAIN") ?? "";
        var localDomain = PromptOptionalText(
            "SMTP [bold green]EHLO Local Domain[/]",
            existingLocalDomain,
            emptyHint: "optional");

        env.Set("WEBPORTAL_EMAIL_PROVIDER", "Smtp");
        env.Set("WEBPORTAL_EMAIL_SMTP_HOST", host);
        env.Set("WEBPORTAL_EMAIL_SMTP_PORT", port.ToString(CultureInfo.InvariantCulture));
        env.Set("WEBPORTAL_EMAIL_SMTP_SECURITY", securityChoice);
        env.Set("WEBPORTAL_EMAIL_SMTP_USERNAME", username);
        if (string.IsNullOrWhiteSpace(username))
        {
            env.Set("WEBPORTAL_EMAIL_SMTP_PASSWORD", "");
        }
        else if (!string.IsNullOrEmpty(password))
        {
            env.Set("WEBPORTAL_EMAIL_SMTP_PASSWORD", password);
        }

        env.Set("WEBPORTAL_EMAIL_SMTP_ENVELOPEFROM", envelopeFrom);
        env.Set("WEBPORTAL_EMAIL_SMTP_LOCALDOMAIN", localDomain);
        return true;
    }

    private static bool ConfigureApiKeyProvider(EnvFile env, string providerName, string apiKeyEnvVar, string secretLabel, string helpText)
    {
        AnsiConsole.MarkupLine($"[grey]{Markup.Escape(helpText)}[/]");

        var apiKey = PromptSecret(env, apiKeyEnvVar, secretLabel);
        PromptCommonEmailFields(env, out _);

        env.Set("WEBPORTAL_EMAIL_PROVIDER", providerName);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            env.Set(apiKeyEnvVar, apiKey);
        }

        return true;
    }

    private static bool ConfigureMailgun(EnvFile env)
    {
        AnsiConsole.MarkupLine("[grey]Get your API key and verified domain from Mailgun (free tier: 100 emails/day).[/]");

        var currentRegion = env.GetOrDefault("WEBPORTAL_EMAIL_MAILGUN_REGION", DefaultMailgunRegion)!;
        var region = AnsiConsole.Prompt(
            new SelectionPrompt<string>()
                .Title($"Select Mailgun [bold cyan]Region[/] [grey](current: {Markup.Escape(currentRegion)})[/]:")
                .AddChoices("US", "EU"));

        var existingDomain = env.GetOrDefault("WEBPORTAL_EMAIL_MAILGUN_DOMAIN");
        var domainPrompt = new TextPrompt<string>("Mailgun [bold green]Sending Domain[/] (e.g. mg.example.com):")
            .Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Domain cannot be empty.[/]"));
        if (!string.IsNullOrWhiteSpace(existingDomain))
        {
            domainPrompt.DefaultValue(existingDomain);
        }

        var domain = AnsiConsole.Prompt(domainPrompt).Trim();
        var apiKey = PromptSecret(env, "WEBPORTAL_EMAIL_MAILGUN_APIKEY", "Mailgun API Key");

        PromptCommonEmailFields(env, out _);

        env.Set("WEBPORTAL_EMAIL_PROVIDER", "Mailgun");
        env.Set("WEBPORTAL_EMAIL_MAILGUN_REGION", region);
        env.Set("WEBPORTAL_EMAIL_MAILGUN_DOMAIN", domain);
        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            env.Set("WEBPORTAL_EMAIL_MAILGUN_APIKEY", apiKey);
        }

        return true;
    }

    private static bool ConfigurePostmark(EnvFile env)
    {
        AnsiConsole.MarkupLine("[grey]Get your Server API Token from Postmark (free developer tier: 100 emails/month).[/]");

        var serverToken = PromptSecret(env, "WEBPORTAL_EMAIL_POSTMARK_SERVERTOKEN", "Postmark Server API Token");

        var existingStream = env.GetOrDefault("WEBPORTAL_EMAIL_POSTMARK_MESSAGESTREAM", DefaultPostmarkMessageStream)!;
        var stream = AnsiConsole.Prompt(
            new TextPrompt<string>("Postmark [bold green]Message Stream[/]:")
                .DefaultValue(existingStream)
                .Validate(value => !string.IsNullOrWhiteSpace(value)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Message Stream cannot be empty.[/]"))).Trim();

        PromptCommonEmailFields(env, out _);

        env.Set("WEBPORTAL_EMAIL_PROVIDER", "Postmark");
        if (!string.IsNullOrWhiteSpace(serverToken))
        {
            env.Set("WEBPORTAL_EMAIL_POSTMARK_SERVERTOKEN", serverToken);
        }

        env.Set("WEBPORTAL_EMAIL_POSTMARK_MESSAGESTREAM", stream);
        return true;
    }

    private static void PromptCommonEmailFields(EnvFile env, out string fromAddress)
    {
        var existingFrom = env.GetOrDefault("WEBPORTAL_EMAIL_FROMADDRESS");
        var fromPrompt = new TextPrompt<string>("[bold green]From Email Address[/] (e.g. noreply@example.com):")
            .Validate(value => IsValidEmailAddress(value)
                ? ValidationResult.Success()
                : ValidationResult.Error("[red]Enter a valid email address.[/]"));
        if (!string.IsNullOrWhiteSpace(existingFrom))
        {
            fromPrompt.DefaultValue(existingFrom);
        }

        fromAddress = AnsiConsole.Prompt(fromPrompt).Trim();

        var existingFromName = env.GetOrDefault("WEBPORTAL_EMAIL_FROMNAME", DefaultEmailFromName)!;
        var fromName = AnsiConsole.Prompt(
            new TextPrompt<string>("[bold green]From Display Name[/]:")
                .DefaultValue(existingFromName)
                .AllowEmpty()).Trim();

        var existingReplyTo = env.GetOrDefault("WEBPORTAL_EMAIL_REPLYTOADDRESS") ?? "";
        var replyTo = PromptOptionalEmail(
            "[bold green]Reply-To Address[/]",
            existingReplyTo,
            emptyHint: "optional, press Enter to skip");

        env.Set("WEBPORTAL_EMAIL_FROMADDRESS", fromAddress);
        env.Set("WEBPORTAL_EMAIL_FROMNAME", string.IsNullOrWhiteSpace(fromName) ? DefaultEmailFromName : fromName);
        env.Set("WEBPORTAL_EMAIL_REPLYTOADDRESS", replyTo);
    }

    private static string PromptOptionalText(string label, string existingValue, string emptyHint)
    {
        var hasExisting = !string.IsNullOrWhiteSpace(existingValue);
        var promptText = hasExisting
            ? $"{label} (press Enter to keep, or '-' to clear):"
            : $"{label} ({emptyHint}):";

        var result = AnsiConsole.Prompt(
            new TextPrompt<string>(promptText)
                .DefaultValue(existingValue)
                .AllowEmpty()).Trim();

        return hasExisting && string.Equals(result, "-", StringComparison.Ordinal) ? "" : result;
    }

    private static string PromptOptionalEmail(string label, string existingValue, string emptyHint)
    {
        var hasExisting = !string.IsNullOrWhiteSpace(existingValue);
        var promptText = hasExisting
            ? $"{label} (press Enter to keep, or '-' to clear):"
            : $"{label} ({emptyHint}):";

        var result = AnsiConsole.Prompt(
            new TextPrompt<string>(promptText)
                .DefaultValue(existingValue)
                .AllowEmpty()
                .Validate(value =>
                {
                    var trimmed = value.Trim();
                    if (string.IsNullOrEmpty(trimmed) ||
                        (hasExisting && string.Equals(trimmed, "-", StringComparison.Ordinal)) ||
                        IsValidEmailAddress(trimmed))
                    {
                        return ValidationResult.Success();
                    }

                    return ValidationResult.Error("[red]Enter a valid email address or leave empty.[/]");
                })).Trim();

        return hasExisting && string.Equals(result, "-", StringComparison.Ordinal) ? "" : result;
    }

    private static string PromptSecret(EnvFile env, string envKey, string label, bool trim = true)
    {
        var existing = env.GetOrDefault(envKey);
        var hasExisting = !string.IsNullOrWhiteSpace(existing);

        var promptText = hasExisting
            ? $"[bold green]{Markup.Escape(label)}[/] (press Enter to keep existing):"
            : $"[bold green]{Markup.Escape(label)}[/]:";

        var prompt = new TextPrompt<string>(promptText).Secret();
        if (hasExisting)
        {
            prompt.AllowEmpty();
        }
        else
        {
            prompt.Validate(value => !string.IsNullOrWhiteSpace(value)
                ? ValidationResult.Success()
                : ValidationResult.Error($"[red]{Markup.Escape(label)} cannot be empty.[/]"));
        }

        var result = AnsiConsole.Prompt(prompt);
        return trim ? result.Trim() : result;
    }

    private static async Task<bool> SendTestEmailAsync(string workingDirectory, bool hasPendingWebPortalChanges, CancellationToken cancellationToken)
    {
        var entries = await DockerComposeService.GetPsAsync(workingDirectory, cancellationToken);
        var webPortalRunning = entries.Any(e =>
            string.Equals(e.Service, "web-portal", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.State, "running", StringComparison.OrdinalIgnoreCase));

        if (!webPortalRunning)
        {
            AnsiConsole.MarkupLine("[yellow]The web-portal container is not currently running.[/] Start the server first so the test email can be sent from inside the web-portal container.");
            return false;
        }

        var recreatedWebPortal = false;
        if (hasPendingWebPortalChanges &&
            AnsiConsole.Confirm("Recreate [cyan]web-portal[/] now so the saved email configuration is applied before testing?", defaultValue: true))
        {
            var upCode = await DockerComposeService.RunComposeStreamingAsync(workingDirectory, ["up", "-d", "web-portal"], cancellationToken: cancellationToken);
            if (upCode is not 0)
            {
                AnsiConsole.MarkupLine("[bold red]Failed to recreate web-portal container.[/]");
                return false;
            }

            recreatedWebPortal = true;
        }

        var recipient = AnsiConsole.Prompt(
            new TextPrompt<string>("Recipient [bold green]email address[/] for test email:")
                .Validate(value => IsValidEmailAddress(value)
                    ? ValidationResult.Success()
                    : ValidationResult.Error("[red]Enter a valid email address.[/]"))).Trim();

        var (exitCode, stdout, stderr) = await AnsiConsole.Status()
            .Spinner(Spinner.Known.Dots)
            .StartAsync(
                $"Sending test email to [cyan]{Markup.Escape(recipient)}[/]...",
                async _ => await DockerComposeService.RunComposeCaptureAsync(
                    workingDirectory,
                    ["exec", "-T", "web-portal", "dotnet", "Solace.WebPortal.dll", "--test-email", recipient],
                    cancellationToken: cancellationToken));

        if (exitCode is 0)
        {
            if (!string.IsNullOrWhiteSpace(stdout))
            {
                AnsiConsole.MarkupLine($"[green]{Markup.Escape(stdout.Trim())}[/]");
            }
            else
            {
                AnsiConsole.MarkupLine($"[green]Test email sent to {Markup.Escape(recipient)}.[/]");
            }

            AnsiConsole.MarkupLine("[bold]If you don't see it, please check your spam or junk folder.[/]");
        }
        else
        {
            AnsiConsole.MarkupLine("[bold red]Failed to send test email.[/]");
            if (!string.IsNullOrWhiteSpace(stderr))
            {
                AnsiConsole.MarkupLine($"[grey]{Markup.Escape(stderr.Trim())}[/]");
            }

            if (!string.IsNullOrWhiteSpace(stdout))
            {
                AnsiConsole.MarkupLine($"[grey]{Markup.Escape(stdout.Trim())}[/]");
            }
        }

        return recreatedWebPortal;
    }
}
