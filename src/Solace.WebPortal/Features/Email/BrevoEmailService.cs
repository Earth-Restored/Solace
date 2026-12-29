using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class BrevoEmailService(
    HttpClient httpClient,
    IOptions<EmailConfiguration> options,
    ILogger<BrevoEmailService> logger) : IEmailService
{
    private static readonly Uri EndpointUri = new("https://api.brevo.com/v3/smtp/email");

    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var payload = new BrevoRequest
        {
            Sender = new BrevoAddress(
                config.FromAddress!.Trim(),
                string.IsNullOrWhiteSpace(config.FromName) ? null : config.FromName.Trim()),
            To = [new BrevoAddress(message.ToEmail.Trim(), null)],
            ReplyTo = string.IsNullOrWhiteSpace(config.ReplyToAddress)
                ? null
                : new BrevoAddress(config.ReplyToAddress.Trim(), null),
            Subject = message.Subject,
            HtmlContent = message.HtmlBody,
            TextContent = message.TextBody,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUri)
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Add("api-key", config.Brevo.ApiKey!.Trim());
        request.Headers.Add("Accept", "application/json");
        request.Headers.UserAgent.Add(EmailServiceCollectionExtensions.UserAgent);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            LogApiError(logger, response.StatusCode, body);
            throw new HttpRequestException($"Brevo API returned HTTP {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        LogEmailSent(logger);
    }

    private sealed record BrevoAddress(
        [property: JsonPropertyName("email")] string Email,
        [property: JsonPropertyName("name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name);

    private sealed record BrevoRequest
    {
        [JsonPropertyName("sender")]
        public required BrevoAddress Sender { get; init; }

        [JsonPropertyName("to")]
        public required BrevoAddress[] To { get; init; }

        [JsonPropertyName("replyTo")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BrevoAddress? ReplyTo { get; init; }

        [JsonPropertyName("subject")]
        public required string Subject { get; init; }

        [JsonPropertyName("htmlContent")]
        public required string HtmlContent { get; init; }

        [JsonPropertyName("textContent")]
        public required string TextContent { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via Brevo API")]
    private static partial void LogEmailSent(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Brevo API returned non-success status code {StatusCode}: {ResponseBody}")]
    private static partial void LogApiError(ILogger logger, HttpStatusCode StatusCode, string ResponseBody);
}
