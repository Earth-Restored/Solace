namespace Solace.WebPortal.Features.Email;

public enum EmailProvider
{
    NoOp,
    Smtp,
    Brevo,
    Resend,
    Mailgun,
    Postmark,
    SendGrid,
}
