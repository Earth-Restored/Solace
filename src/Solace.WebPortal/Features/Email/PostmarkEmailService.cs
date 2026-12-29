using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class PostmarkEmailService(
    HttpClient httpClient,
    IOptions<EmailConfiguration> options,
    ILogger<PostmarkEmailService> logger) : IEmailService
{
    private static readonly Uri EndpointUri = new("https://api.postmarkapp.com/email");

    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var stream = string.IsNullOrWhiteSpace(config.Postmark.MessageStream)
            ? "outbound"
            : config.Postmark.MessageStream.Trim();

        var payload = new PostmarkRequest
        {
            From = config.FormatFromHeader(),
            To = message.ToEmail.Trim(),
            ReplyTo = string.IsNullOrWhiteSpace(config.ReplyToAddress) ? null : config.ReplyToAddress.Trim(),
            Subject = message.Subject,
            HtmlBody = message.HtmlBody,
            TextBody = message.TextBody,
            MessageStream = stream,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUri)
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Add("X-Postmark-Server-Token", config.Postmark.ServerToken!.Trim());
        request.Headers.Add("Accept", "application/json");
        request.Headers.UserAgent.Add(EmailServiceCollectionExtensions.UserAgent);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            LogApiError(logger, response.StatusCode, body);
            throw new HttpRequestException($"Postmark API returned HTTP {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        LogEmailSent(logger);
    }

    private sealed record PostmarkRequest
    {
        [JsonPropertyName("From")]
        public required string From { get; init; }

        [JsonPropertyName("To")]
        public required string To { get; init; }

        [JsonPropertyName("ReplyTo")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ReplyTo { get; init; }

        [JsonPropertyName("Subject")]
        public required string Subject { get; init; }

        [JsonPropertyName("HtmlBody")]
        public required string HtmlBody { get; init; }

        [JsonPropertyName("TextBody")]
        public required string TextBody { get; init; }

        [JsonPropertyName("MessageStream")]
        public required string MessageStream { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via Postmark API")]
    private static partial void LogEmailSent(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Postmark API returned non-success status code {StatusCode}: {ResponseBody}")]
    private static partial void LogApiError(ILogger logger, HttpStatusCode StatusCode, string ResponseBody);
}
