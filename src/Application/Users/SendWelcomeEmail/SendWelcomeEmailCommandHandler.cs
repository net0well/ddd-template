using Application.Abstractions.Mail;
using Application.Abstractions.Messaging;
using Domain.Users;
using SharedKernel.Results;

namespace Application.Users.SendWelcomeEmail;

/// <remarks>
/// A user who no longer exists (removed before the job ran) gets no e-mail: the result is <c>Users.NotFound</c>,
/// which fails the job at once instead of retrying it, since no attempt can bring the user back.
/// </remarks>
internal sealed class SendWelcomeEmailCommandHandler(IUsersRepository users, IEmailSender emailSender)
    : ICommandHandler<SendWelcomeEmailCommand>
{
    public async Task<CommandResult> Handle(SendWelcomeEmailCommand command, CancellationToken cancellationToken)
    {
        User? user = await users.GetByIdAsync(command.UserId, cancellationToken);

        if (user is null)
        {
            return CommandResult.Fail(UserErrors.NotFound(command.UserId));
        }

        await emailSender.SendAsync(
            user.Email.Value,
            "Welcome!",
            "Thanks for registering. We're glad to have you on board.",
            cancellationToken);

        return CommandResult.Ok();
    }
}
