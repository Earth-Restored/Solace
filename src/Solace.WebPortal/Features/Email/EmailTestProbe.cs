using System.Globalization;

namespace Solace.WebPortal.Features.Email;

internal static class EmailTestProbe
{
    public static async Task<(bool Handled, int ExitCode)> TryRunAsync(string[] args)
    {
        var isTestEmail = false;
        string? recipient = null;

        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--test-email", StringComparison.OrdinalIgnoreCase))
            {
                isTestEmail = true;
                if (i + 1 < args.Length && !args[i + 1].StartsWith('-'))
                {
                    recipient = args[++i];
                }
            }
        }

        if (!isTestEmail)
        {
            return (false, 0);
        }

        if (string.IsNullOrWhiteSpace(recipient) || !EmailConfiguration.IsValidEmailAddress(recipient))
        {
            Console.Error.WriteLine("Error: --test-email requires a valid recipient email address.");
            return (true, 1);
        }

        var environmentName = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environments.Production;

        var configuration = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .AddJsonFile($"appsettings.{environmentName}.json", optional: true, reloadOnChange: false)
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();

        var services = new ServiceCollection();
        services.AddLogging(logging =>
        {
            logging.AddSimpleConsole(console =>
            {
                console.SingleLine = true;
            });
            logging.AddConsole(console =>
            {
                console.LogToStandardErrorThreshold = LogLevel.Warning;
            });
            logging.SetMinimumLevel(LogLevel.Warning);
        });

        var registration = services.AddSolaceEmail(configuration);
        if (!registration.IsEnabled)
        {
            if (registration.ValidationError is not null)
            {
                Console.Error.WriteLine($"Error: Email configuration for '{registration.DisplayConfiguredProvider}' is invalid: {registration.ValidationError}");
            }
            else
            {
                Console.Error.WriteLine("Error: Email sending is disabled (Email:Provider is NoOp). Configure an email provider first.");
            }

            return (true, 1);
        }

        await using var serviceProvider = services.BuildServiceProvider();
        var emailService = serviceProvider.GetRequiredService<IEmailService>();

        var timestamp = DateTimeOffset.UtcNow.ToString("u", CultureInfo.InvariantCulture);
        var message = new EmailMessage(
            ToEmail: recipient.Trim(),
            Subject: "Solace Test Email",
            HtmlBody: $"<p>This is a test email from your <strong>Solace</strong> server.</p><p>Provider: <code>{registration.EffectiveProvider}</code><br />Sent at: {timestamp}</p>",
            TextBody: $"This is a test email from your Solace server.\n\nProvider: {registration.EffectiveProvider}\nSent at: {timestamp}");

        try
        {
            await emailService.SendAsync(message);
            Console.WriteLine($"Test email sent to {recipient.Trim()} via {registration.EffectiveProvider}.");
            return (true, 0);
        }
        catch (Exception exception)
        {
            var details = exception.InnerException is not null &&
                !string.IsNullOrWhiteSpace(exception.InnerException.Message) &&
                !string.Equals(exception.InnerException.Message, exception.Message, StringComparison.Ordinal)
                ? $"{exception.Message} ({exception.InnerException.Message})"
                : exception.Message;
            Console.Error.WriteLine($"Error: Failed to send test email via {registration.EffectiveProvider}: {details}");
            return (true, 1);
        }
    }
}
