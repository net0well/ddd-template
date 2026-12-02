using Application.Abstractions.Messaging;

namespace Application.Users.Register;

// Not an ITransactionalCommand: the handler saves once, which is atomic already, and a transaction would hold a
// pooled connection while the password is hashed (PBKDF2, CPU-bound).
public sealed record RegisterUserCommand(string Email, string FirstName, string LastName, string Password)
    : ICommand<Guid>;
