using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class SendGridEmailService(
    HttpClient httpClient,
    IOptions<EmailConfiguration> options,
    ILogger<SendGridEmailService> logger) : IEmailService
{
    private static readonly Uri EndpointUri = new("https://api.sendgrid.com/v3/mail/send");

    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var payload = new SendGridRequest
        {
            Personalizations = [new SendGridPersonalization([new SendGridAddress(message.ToEmail.Trim(), null)])],
            From = new SendGridAddress(
                config.FromAddress!.Trim(),
                string.IsNullOrWhiteSpace(config.FromName) ? null : config.FromName.Trim()),
            ReplyTo = string.IsNullOrWhiteSpace(config.ReplyToAddress)
                ? null
                : new SendGridAddress(config.ReplyToAddress.Trim(), null),
            Subject = message.Subject,
            Content =
            [
                new SendGridContent("text/plain", message.TextBody),
                new SendGridContent("text/html", message.HtmlBody),
            ],
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUri)
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.SendGrid.ApiKey!.Trim());
        request.Headers.UserAgent.Add(EmailServiceCollectionExtensions.UserAgent);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            LogApiError(logger, response.StatusCode, body);
            throw new HttpRequestException($"SendGrid API returned HTTP {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        LogEmailSent(logger);
    }

    private sealed record SendGridAddress(
        [property: JsonPropertyName("email")] string Email,
        [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name);

    private sealed record SendGridPersonalization(
        [property: JsonPropertyName("to")] SendGridAddress[] To);

    private sealed record SendGridContent(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("value")] string Value);

    private sealed record SendGridRequest
    {
        [JsonPropertyName("personalizations")]
        public required SendGridPersonalization[] Personalizations { get; init; }

        [JsonPropertyName("from")]
        public required SendGridAddress From { get; init; }

        [JsonPropertyName("reply_to")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SendGridAddress? ReplyTo { get; init; }

        [JsonPropertyName("subject")]
        public required string Subject { get; init; }

        [JsonPropertyName("content")]
        public required SendGridContent[] Content { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via SendGrid API")]
    private static partial void LogEmailSent(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "SendGrid API returned non-success status code {StatusCode}: {ResponseBody}")]
    private static partial void LogApiError(ILogger logger, HttpStatusCode StatusCode, string ResponseBody);
}
