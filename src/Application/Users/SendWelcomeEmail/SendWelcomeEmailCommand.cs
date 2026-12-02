using Application.Abstractions.Messaging;

namespace Application.Users.SendWelcomeEmail;

/// <remarks>
/// Only the user id: Hangfire stores the arguments of a job, shows them on its dashboard and keeps those of failed
/// jobs, so personal data such as the e-mail is read when the job runs instead.
/// </remarks>
public sealed record SendWelcomeEmailCommand(Guid UserId) : ICommand;
