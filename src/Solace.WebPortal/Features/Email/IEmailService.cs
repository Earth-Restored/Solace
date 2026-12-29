namespace Solace.WebPortal.Features.Email;

public interface IEmailService
{
    bool IsEnabled { get; }

    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}
