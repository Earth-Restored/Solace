using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class MailgunEmailService(
    HttpClient httpClient,
    IOptions<EmailConfiguration> options,
    ILogger<MailgunEmailService> logger) : IEmailService
{
    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var domain = config.Mailgun.Domain!.Trim();
        var isEu = string.Equals(config.Mailgun.Region?.Trim(), "EU", StringComparison.OrdinalIgnoreCase);
        var host = isEu ? "api.eu.mailgun.net" : "api.mailgun.net";
        var endpointUri = new Uri($"https://{host}/v3/{Uri.EscapeDataString(domain)}/messages");

        var formFields = new List<KeyValuePair<string, string>>
        {
            new("from", config.FormatFromHeader()),
            new("to", message.ToEmail.Trim()),
            new("subject", message.Subject),
            new("text", message.TextBody),
            new("html", message.HtmlBody),
        };

        if (!string.IsNullOrWhiteSpace(config.ReplyToAddress))
        {
            formFields.Add(new("h:Reply-To", config.ReplyToAddress.Trim()));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, endpointUri)
        {
            Content = new FormUrlEncodedContent(formFields),
        };

        var authToken = Convert.ToBase64String(Encoding.ASCII.GetBytes($"api:{config.Mailgun.ApiKey!.Trim()}"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", authToken);
        request.Headers.UserAgent.Add(EmailServiceCollectionExtensions.UserAgent);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            LogApiError(logger, response.StatusCode, body);
            throw new HttpRequestException($"Mailgun API returned HTTP {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        LogEmailSent(logger, domain);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via Mailgun API for domain {Domain}")]
    private static partial void LogEmailSent(ILogger logger, string Domain);

    [LoggerMessage(Level = LogLevel.Error, Message = "Mailgun API returned non-success status code {StatusCode}: {ResponseBody}")]
    private static partial void LogApiError(ILogger logger, HttpStatusCode StatusCode, string ResponseBody);
}
