namespace Solace.WebPortal.Features.Email;

internal sealed class NoOpEmailService : IEmailService
{
    public bool IsEnabled => false;

    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
    }
}
