using SharedKernel.Notifications;

namespace Domain.Users;

/// <summary>
/// Notifications of the users feature. Keys follow <c>"Users.{Reason}"</c>; messages are for the end user.
/// </summary>
public static class UserErrors
{
    public static readonly Notification NotFoundByEmail = Notification.NotFound(
        "Users.NotFoundByEmail",
        "Não existe usuário com o e-mail informado.");

    public static readonly Notification Forbidden = Notification.Forbidden(
        "Users.Forbidden",
        "Você não tem permissão para realizar esta ação.");

    public static readonly Notification EmailNotUnique = Notification.Conflict(
        "Users.EmailNotUnique",
        "O e-mail informado já está em uso.");

    // One message for "no such user" and "wrong password": telling them apart lets anyone find out
    // which e-mails are registered.
    public static readonly Notification InvalidCredentials = Notification.Unauthorized(
        "Users.InvalidCredentials",
        "E-mail ou senha incorretos.");

    public static readonly Notification RefreshTokenConflict = Notification.Conflict(
        "Users.RefreshTokenConflict",
        "O refresh token foi usado por outra requisição ao mesmo tempo. Use o token mais recente.");

    public static readonly Notification InvalidRefreshToken = Notification.Unauthorized(
        "Users.InvalidRefreshToken",
        "O refresh token informado é inválido ou expirou.");

    public static readonly Notification EmailRequired = Notification.Validation(
        "Users.EmailRequired",
        "O e-mail é obrigatório.");

    public static readonly Notification EmailTooLong = Notification.Validation(
        "Users.EmailTooLong",
        $"O e-mail deve ter no máximo {Email.MaxLength} caracteres.");

    public static readonly Notification EmailInvalid = Notification.Validation(
        "Users.EmailInvalid",
        "O e-mail informado não é válido.");

    public static readonly Notification FirstNameRequired = Notification.Validation(
        "Users.FirstNameRequired",
        "O nome é obrigatório.");

    public static readonly Notification FirstNameTooLong = Notification.Validation(
        "Users.FirstNameTooLong",
        $"O nome deve ter no máximo {User.NameMaxLength} caracteres.");

    public static readonly Notification LastNameRequired = Notification.Validation(
        "Users.LastNameRequired",
        "O sobrenome é obrigatório.");

    public static readonly Notification LastNameTooLong = Notification.Validation(
        "Users.LastNameTooLong",
        $"O sobrenome deve ter no máximo {User.NameMaxLength} caracteres.");

    public static Notification NotFound(Guid userId) => Notification.NotFound(
        "Users.NotFound",
        $"O usuário com Id = '{userId}' não foi encontrado.");

    public static Notification UnknownRole(string role) => Notification.BusinessRule(
        "Users.UnknownRole",
        $"O papel '{role}' não existe.");
}
