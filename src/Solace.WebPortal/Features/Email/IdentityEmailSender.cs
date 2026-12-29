using Microsoft.AspNetCore.Identity;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Email;

internal sealed class IdentityEmailSender(
    IEmailService emailService,
    EmailTemplateRenderer templateRenderer) : IEmailSender<ApplicationUser>
{
    public Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink)
        => emailService.SendAsync(templateRenderer.RenderConfirmationLink(email, confirmationLink));

    public Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink)
        => emailService.SendAsync(templateRenderer.RenderPasswordResetLink(email, resetLink));

    public Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode)
        => emailService.SendAsync(templateRenderer.RenderPasswordResetCode(email, resetCode));
}
