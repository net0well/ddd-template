using SharedKernel.Notifications;

namespace Domain.Todos;

/// <summary>
/// Notifications of the to-do feature. Keys follow <c>"TodoItems.{Reason}"</c>; messages are for the end user.
/// </summary>
public static class TodoItemErrors
{
    public static readonly Notification UserRequired = Notification.Validation(
        "TodoItems.UserRequired",
        "O item precisa pertencer a um usuário.");

    public static readonly Notification DescriptionRequired = Notification.Validation(
        "TodoItems.DescriptionRequired",
        "A descrição é obrigatória.");

    public static readonly Notification DescriptionTooLong = Notification.Validation(
        "TodoItems.DescriptionTooLong",
        $"A descrição deve ter no máximo {TodoItem.DescriptionMaxLength} caracteres.");

    public static readonly Notification InvalidPriority = Notification.Validation(
        "TodoItems.InvalidPriority",
        "A prioridade informada não é válida.");

    public static readonly Notification TooManyLabels = Notification.Validation(
        "TodoItems.TooManyLabels",
        $"Um item pode ter no máximo {TodoItem.MaxLabels} etiquetas.");

    public static readonly Notification LabelRequired = Notification.Validation(
        "TodoItems.LabelRequired",
        "As etiquetas não podem ser vazias.");

    public static readonly Notification LabelTooLong = Notification.Validation(
        "TodoItems.LabelTooLong",
        $"Cada etiqueta deve ter no máximo {TodoItem.LabelMaxLength} caracteres.");

    public static Notification NotFound(Guid todoItemId) => Notification.NotFound(
        "TodoItems.NotFound",
        $"O item com Id = '{todoItemId}' não foi encontrado.");

    public static Notification AlreadyCompleted(Guid todoItemId) => Notification.BusinessRule(
        "TodoItems.AlreadyCompleted",
        $"O item com Id = '{todoItemId}' já está concluído.");
}
