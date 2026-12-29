using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class ResendEmailService(
    HttpClient httpClient,
    IOptions<EmailConfiguration> options,
    ILogger<ResendEmailService> logger) : IEmailService
{
    private static readonly Uri EndpointUri = new("https://api.resend.com/emails");

    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var payload = new ResendRequest
        {
            From = config.FormatFromHeader(),
            To = [message.ToEmail.Trim()],
            ReplyTo = string.IsNullOrWhiteSpace(config.ReplyToAddress) ? null : config.ReplyToAddress.Trim(),
            Subject = message.Subject,
            Html = message.HtmlBody,
            Text = message.TextBody,
        };

        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointUri)
        {
            Content = JsonContent.Create(payload),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.Resend.ApiKey!.Trim());
        request.Headers.UserAgent.Add(EmailServiceCollectionExtensions.UserAgent);

        using var response = await httpClient.SendAsync(request, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            LogApiError(logger, response.StatusCode, body);
            throw new HttpRequestException($"Resend API returned HTTP {(int)response.StatusCode}.", inner: null, response.StatusCode);
        }

        LogEmailSent(logger);
    }

    private sealed record ResendRequest
    {
        [JsonPropertyName("from")]
        public required string From { get; init; }

        [JsonPropertyName("to")]
        public required string[] To { get; init; }

        [JsonPropertyName("reply_to")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? ReplyTo { get; init; }

        [JsonPropertyName("subject")]
        public required string Subject { get; init; }

        [JsonPropertyName("html")]
        public required string Html { get; init; }

        [JsonPropertyName("text")]
        public required string Text { get; init; }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via Resend API")]
    private static partial void LogEmailSent(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Resend API returned non-success status code {StatusCode}: {ResponseBody}")]
    private static partial void LogApiError(ILogger logger, HttpStatusCode StatusCode, string ResponseBody);
}
