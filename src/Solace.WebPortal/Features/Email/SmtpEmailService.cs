using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using MimeKit.Utils;

namespace Solace.WebPortal.Features.Email;

internal sealed partial class SmtpEmailService(
    IOptions<EmailConfiguration> options,
    ILogger<SmtpEmailService> logger) : IEmailService
{
    public bool IsEnabled => true;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var config = options.Value;
        var host = config.Smtp.Host!.Trim();

        try
        {
            using var mimeMessage = BuildMimeMessage(config, message, out var envelopeSender);
            var recipient = mimeMessage.To.Mailboxes.First();

            using var client = new SmtpClient
            {
                Timeout = Math.Clamp(config.Smtp.TimeoutSeconds, 1, 300) * 1000,
            };

            if (!string.IsNullOrWhiteSpace(config.Smtp.LocalDomain))
            {
                client.LocalDomain = config.Smtp.LocalDomain.Trim();
            }

            var secureSocketOptions = MapSecurityMode(config.Smtp.Security);

            await client.ConnectAsync(host, config.Smtp.Port, secureSocketOptions, cancellationToken);

            if (!string.IsNullOrWhiteSpace(config.Smtp.Username))
            {
                await client.AuthenticateAsync(
                    config.Smtp.Username.Trim(),
                    config.Smtp.Password ?? string.Empty,
                    cancellationToken);
            }

            var sendRequest = new SmtpSendRequest(mimeMessage, envelopeSender, [recipient]);
            await client.SendAsync(FormatOptions.Default, sendRequest, cancellationToken);
            LogEmailSent(logger, host, config.Smtp.Port);

            try
            {
                if (client.IsConnected)
                {
                    await client.DisconnectAsync(quit: true, cancellationToken);
                }
            }
            catch (Exception disconnectException)
            {
                LogDisconnectFailed(logger, host, config.Smtp.Port, disconnectException);
            }
        }
        catch (Exception exception)
        {
            LogSendFailed(logger, host, config.Smtp.Port, exception);
            throw;
        }
    }

    internal static MimeMessage BuildMimeMessage(
        EmailConfiguration config,
        EmailMessage message,
        out MailboxAddress envelopeSender)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(message);

        var fromAddress = config.FromAddress!.Trim();
        var fromName = config.FromName?.Trim();
        var fromMailbox = string.IsNullOrEmpty(fromName)
            ? MailboxAddress.Parse(fromAddress)
            : new MailboxAddress(fromName, fromAddress);

        var envelopeAddress = !string.IsNullOrWhiteSpace(config.Smtp.EnvelopeFrom)
            ? config.Smtp.EnvelopeFrom.Trim()
            : fromMailbox.Address;
        envelopeSender = new MailboxAddress(string.Empty, MailboxAddress.Parse(envelopeAddress).Address);

        var mimeMessage = new MimeMessage
        {
            Subject = message.Subject,
            Date = DateTimeOffset.UtcNow,
        };

        mimeMessage.From.Add(fromMailbox);
        mimeMessage.To.Add(MailboxAddress.Parse(message.ToEmail.Trim()));

        if (!string.IsNullOrWhiteSpace(config.ReplyToAddress))
        {
            mimeMessage.ReplyTo.Add(MailboxAddress.Parse(config.ReplyToAddress.Trim()));
        }

        var domainStart = fromMailbox.Address.IndexOf('@', StringComparison.Ordinal);
        if (domainStart > 0 && domainStart < fromMailbox.Address.Length - 1)
        {
            var senderDomain = fromMailbox.Address[(domainStart + 1)..];
            mimeMessage.MessageId = MimeUtils.GenerateMessageId(senderDomain);
        }
        else
        {
            mimeMessage.MessageId = MimeUtils.GenerateMessageId();
        }

        var bodyBuilder = new BodyBuilder
        {
            TextBody = message.TextBody,
            HtmlBody = message.HtmlBody,
        };
        mimeMessage.Body = bodyBuilder.ToMessageBody();

        return mimeMessage;
    }

    internal static SecureSocketOptions MapSecurityMode(SmtpSecurityMode mode)
        => mode switch
        {
            SmtpSecurityMode.None => SecureSocketOptions.None,
            SmtpSecurityMode.StartTls => SecureSocketOptions.StartTls,
            SmtpSecurityMode.StartTlsWhenAvailable => SecureSocketOptions.StartTlsWhenAvailable,
            SmtpSecurityMode.SslOnConnect => SecureSocketOptions.SslOnConnect,
            _ => SecureSocketOptions.Auto,
        };

    [LoggerMessage(Level = LogLevel.Information, Message = "Sent email via SMTP server {Host}:{Port}")]
    private static partial void LogEmailSent(ILogger logger, string Host, int Port);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to send email via SMTP server {Host}:{Port}")]
    private static partial void LogSendFailed(ILogger logger, string Host, int Port, Exception exception);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to cleanly disconnect from SMTP server {Host}:{Port} after sending email")]
    private static partial void LogDisconnectFailed(ILogger logger, string Host, int Port, Exception exception);
}
