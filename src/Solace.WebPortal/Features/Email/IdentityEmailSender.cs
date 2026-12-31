using Microsoft.AspNetCore.Identity;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Features.Email;

internal sealed class IdentityEmailSender(
    IEmailService emailService,
    EmailTemplateRenderer templateRenderer) : IEmailSender<ApplicationUser>
{
    public async Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink)
        => await emailService.SendAsync(templateRenderer.RenderConfirmationLink(email, confirmationLink));

    public async Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink)
        => await emailService.SendAsync(templateRenderer.RenderPasswordResetLink(email, resetLink));

    public async Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode)
        => await emailService.SendAsync(templateRenderer.RenderPasswordResetCode(email, resetCode));
}
