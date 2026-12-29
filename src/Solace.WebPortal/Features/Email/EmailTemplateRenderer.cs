using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class EmailTemplateRenderer(
    IConfiguration configuration,
    IOptions<EmailConfiguration> options,
    ILogger<EmailTemplateRenderer> logger)
{
    internal const string EmailTemplatesSubdirectory = "email";
    internal const string SubjectsFileName = "subjects.json";

    internal const string ConfirmEmailHtmlFileName = "confirm-email.html";
    internal const string ConfirmEmailTextFileName = "confirm-email.txt";
    internal const string ResetPasswordHtmlFileName = "reset-password.html";
    internal const string ResetPasswordTextFileName = "reset-password.txt";
    internal const string ResetPasswordCodeHtmlFileName = "reset-password-code.html";
    internal const string ResetPasswordCodeTextFileName = "reset-password-code.txt";

    internal const string DefaultConfirmEmailSubject = "Confirm your {{ServerName}} email";
    internal const string DefaultResetPasswordSubject = "Reset your {{ServerName}} password";
    internal const string DefaultResetPasswordCodeSubject = "Reset your {{ServerName}} password";

    internal const string DefaultConfirmEmailHtml = """
        <p>Please confirm your {{ServerName}} account by clicking the link below:</p>
        <p><a href="{{Link}}">Confirm your email</a></p>
        <p>If the button does not work, copy and paste this URL into your browser:<br />{{Link}}</p>
        <p>If you didn't request this email confirmation, you can safely ignore this email.</p>
        """;

    internal const string DefaultConfirmEmailText = """
        Please confirm your {{ServerName}} account by opening the link below:

        {{Link}}

        If you didn't request this email confirmation, you can safely ignore this email.
        """;

    internal const string DefaultResetPasswordHtml = """
        <p>We received a request to reset your {{ServerName}} account password.</p>
        <p><a href="{{Link}}">Reset your password</a></p>
        <p>If the link does not work, copy and paste this URL into your browser:<br />{{Link}}</p>
        <p>If you didn't request a password reset, you can safely ignore this email.</p>
        """;

    internal const string DefaultResetPasswordText = """
        We received a request to reset your {{ServerName}} account password.

        Reset your password using the link below:

        {{Link}}

        If you didn't request a password reset, you can safely ignore this email.
        """;

    internal const string DefaultResetPasswordCodeHtml = """
        <p>Please reset your {{ServerName}} password using the following code:</p>
        <p><strong>{{Code}}</strong></p>
        <p>If you didn't request a password reset, you can safely ignore this email.</p>
        """;

    internal const string DefaultResetPasswordCodeText = """
        Please reset your {{ServerName}} password using the following code:

        {{Code}}

        If you didn't request a password reset, you can safely ignore this email.
        """;

    public EmailMessage RenderConfirmationLink(string toEmail, string confirmationLink)
    {
        var serverName = ResolveServerName();
        var plainLink = WebUtility.HtmlDecode(confirmationLink);
        var htmlLink = HtmlEncoder.Default.Encode(plainLink);
        var htmlServerName = HtmlEncoder.Default.Encode(serverName);

        var subjectTemplate = LoadSubject("ConfirmEmail", DefaultConfirmEmailSubject);
        var htmlTemplate = LoadTemplateFile(ConfirmEmailHtmlFileName, DefaultConfirmEmailHtml);
        var textTemplate = LoadTemplateFile(ConfirmEmailTextFileName, DefaultConfirmEmailText);

        var subject = SanitizeSubject(ReplaceTokens(subjectTemplate, serverName, plainLink, code: null));
        var htmlBody = ReplaceTokens(htmlTemplate, htmlServerName, htmlLink, code: null);
        var textBody = ReplaceTokens(textTemplate, serverName, plainLink, code: null);

        return new EmailMessage(toEmail, subject, htmlBody, textBody);
    }

    public EmailMessage RenderPasswordResetLink(string toEmail, string resetLink)
    {
        var serverName = ResolveServerName();
        var plainLink = WebUtility.HtmlDecode(resetLink);
        var htmlLink = HtmlEncoder.Default.Encode(plainLink);
        var htmlServerName = HtmlEncoder.Default.Encode(serverName);

        var subjectTemplate = LoadSubject("ResetPassword", DefaultResetPasswordSubject);
        var htmlTemplate = LoadTemplateFile(ResetPasswordHtmlFileName, DefaultResetPasswordHtml);
        var textTemplate = LoadTemplateFile(ResetPasswordTextFileName, DefaultResetPasswordText);

        var subject = SanitizeSubject(ReplaceTokens(subjectTemplate, serverName, plainLink, code: null));
        var htmlBody = ReplaceTokens(htmlTemplate, htmlServerName, htmlLink, code: null);
        var textBody = ReplaceTokens(textTemplate, serverName, plainLink, code: null);

        return new EmailMessage(toEmail, subject, htmlBody, textBody);
    }

    public EmailMessage RenderPasswordResetCode(string toEmail, string resetCode)
    {
        var serverName = ResolveServerName();
        var htmlServerName = HtmlEncoder.Default.Encode(serverName);
        var htmlCode = HtmlEncoder.Default.Encode(resetCode);

        var subjectTemplate = LoadSubject("ResetPasswordCode", DefaultResetPasswordCodeSubject);
        var htmlTemplate = LoadTemplateFile(ResetPasswordCodeHtmlFileName, DefaultResetPasswordCodeHtml);
        var textTemplate = LoadTemplateFile(ResetPasswordCodeTextFileName, DefaultResetPasswordCodeText);

        var subject = SanitizeSubject(ReplaceTokens(subjectTemplate, serverName, link: null, resetCode));
        var htmlBody = ReplaceTokens(htmlTemplate, htmlServerName, link: null, htmlCode);
        var textBody = ReplaceTokens(textTemplate, serverName, link: null, resetCode);

        return new EmailMessage(toEmail, subject, htmlBody, textBody);
    }

    private string ResolveServerName()
    {
        var name = options.Value.FromName?.Trim();
        return string.IsNullOrEmpty(name) ? "Solace" : name;
    }

    private string? GetTemplatesDirectory()
    {
        var staticDataPath = configuration["StaticDataPath"];
        return string.IsNullOrWhiteSpace(staticDataPath)
            ? null
            : Path.Combine(staticDataPath, EmailTemplatesSubdirectory);
    }

    private string LoadTemplateFile(string fileName, string fallback)
    {
        var templatesDir = GetTemplatesDirectory();
        if (templatesDir is null)
        {
            return fallback;
        }

        var path = Path.Combine(templatesDir, fileName);
        if (!File.Exists(path))
        {
            return fallback;
        }

        try
        {
            var content = File.ReadAllText(path, Encoding.UTF8);
            return string.IsNullOrWhiteSpace(content) ? fallback : content;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            LogTemplateReadFailed(logger, path, exception);
            return fallback;
        }
    }

    private string LoadSubject(string key, string fallback)
    {
        var templatesDir = GetTemplatesDirectory();
        if (templatesDir is null)
        {
            return fallback;
        }

        var path = Path.Combine(templatesDir, SubjectsFileName);
        if (!File.Exists(path))
        {
            return fallback;
        }

        try
        {
            using var stream = File.OpenRead(path);
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip,
            });

            if (document.RootElement.ValueKind is JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (string.Equals(property.Name, key, StringComparison.OrdinalIgnoreCase) &&
                        property.Value.ValueKind is JsonValueKind.String)
                    {
                        var value = property.Value.GetString();
                        if (!string.IsNullOrWhiteSpace(value))
                        {
                            return value;
                        }
                    }
                }
            }

            return fallback;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            LogTemplateReadFailed(logger, path, exception);
            return fallback;
        }
    }

    private static string ReplaceTokens(string template, string serverName, string? link, string? code)
    {
        var result = template.Replace("{{ServerName}}", serverName, StringComparison.Ordinal);
        if (link is not null)
        {
            result = result.Replace("{{Link}}", link, StringComparison.Ordinal);
        }

        if (code is not null)
        {
            result = result.Replace("{{Code}}", code, StringComparison.Ordinal);
        }

        return result;
    }

    private static string SanitizeSubject(string subject)
        => subject.Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Trim();

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to load email template from '{Path}'; falling back to built-in default")]
    private static partial void LogTemplateReadFailed(ILogger logger, string Path, Exception exception);
}
