using FluentValidation;

namespace Application.Users.Refresh;

internal sealed class RefreshTokenCommandValidator : AbstractValidator<RefreshTokenCommand>
{
    // The tokens issued have 86 characters (64 random bytes in Base64Url); the rest is margin. Anything longer is
    // rejected before it is hashed and looked up.
    public const int MaxLength = 128;

    public RefreshTokenCommandValidator()
    {
        RuleFor(c => c.RefreshToken).NotEmpty().MaximumLength(MaxLength);
    }
}
