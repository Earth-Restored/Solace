namespace Solace.WebPortal.Features.Email;

public sealed record EmailMessage(string ToEmail, string Subject, string HtmlBody, string TextBody);
