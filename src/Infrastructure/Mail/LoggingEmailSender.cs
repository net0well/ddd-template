using Application.Abstractions.Mail;
using Microsoft.Extensions.Logging;
using SharedKernel.DependencyInjection;

namespace Infrastructure.Mail;

/// <summary>
/// Sends nothing: it only logs that an email was due. Replace with a real provider (SMTP, SendGrid, Postmark…) when
/// the service needs to send mail.
/// </summary>
internal sealed partial class LoggingEmailSender(ILogger<LoggingEmailSender> logger) : IEmailSender, IInjectTransient
{
    public Task SendAsync(string recipient, string subject, string body, CancellationToken cancellationToken = default)
    {
        // The recipient is personal data (LGPD/GDPR), so it stays out of the logs.
        LogNotSent(logger, subject);

        return Task.CompletedTask;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Email \"{Subject}\" not sent: no email provider is configured")]
    private static partial void LogNotSent(ILogger logger, string subject);
}
