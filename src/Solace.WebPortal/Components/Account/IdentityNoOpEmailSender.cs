using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Solace.WebPortal.Data;

namespace Solace.WebPortal.Components.Account;

// Remove the "else if (EmailSender is IdentityNoOpEmailSender)" block from RegisterConfirmation.razor after updating with a real implementation.
internal sealed class IdentityNoOpEmailSender : IEmailSender<ApplicationUser>
{
#pragma warning disable CA1859 // Use concrete types when possible for improved performance
    private readonly IEmailSender emailSender = new NoOpEmailSender();
#pragma warning restore CA1859 // Use concrete types when possible for improved performance

    public async Task SendConfirmationLinkAsync(ApplicationUser user, string email, string confirmationLink)
        => await emailSender.SendEmailAsync(email, "Confirm your email", $"Please confirm your account by <a href='{confirmationLink}'>clicking here</a>. If you didn't request this email confirmation, you can ignore this email.");

    public async Task SendPasswordResetLinkAsync(ApplicationUser user, string email, string resetLink)
        => await emailSender.SendEmailAsync(email, "Reset your password", $"Please reset your password by <a href='{resetLink}'>clicking here</a>. If you didn't request a password reset, you can ignore this email.");

    public async Task SendPasswordResetCodeAsync(ApplicationUser user, string email, string resetCode)
        => await emailSender.SendEmailAsync(email, "Reset your password", $"Please reset your password using the following code: {resetCode}. If you didn't request a password reset, you can ignore this email.");
}
