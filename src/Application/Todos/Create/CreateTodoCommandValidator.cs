using Domain.Todos;
using FluentValidation;

namespace Application.Todos.Create;

// The input rules report every problem of the request at once; the aggregate enforces the same limits as invariants,
// so they hold however an item is created.
internal sealed class CreateTodoCommandValidator : AbstractValidator<CreateTodoCommand>
{
    public CreateTodoCommandValidator(TimeProvider timeProvider)
    {
        RuleFor(c => c.Description).NotEmpty().MaximumLength(TodoItem.DescriptionMaxLength);
        RuleFor(c => c.Priority).IsInEnum();
        RuleFor(c => c.DueDate)
            .Must(dueDate => dueDate >= timeProvider.GetUtcNow().UtcDateTime.Date)
            .When(c => c.DueDate.HasValue)
            .WithMessage("A data de vencimento não pode estar no passado.");
        RuleFor(c => c.Labels).NotNull().Must(labels => labels.Count <= TodoItem.MaxLabels)
            .WithMessage($"Um item pode ter no máximo {TodoItem.MaxLabels} etiquetas.");
        RuleForEach(c => c.Labels).NotEmpty().MaximumLength(TodoItem.LabelMaxLength);
    }
}
