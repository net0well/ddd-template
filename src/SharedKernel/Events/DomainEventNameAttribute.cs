namespace SharedKernel.Events;

/// <summary>
/// Stable name a domain event is stored under in the outbox, instead of its CLR type name.
/// </summary>
/// <remarks>
/// With a name, the event class can be renamed or moved to another namespace without stranding the messages still
/// pending under the old type name, which matters during a rolling deploy, when old and new instances share one
/// outbox. Never change a name once messages were written with it. Names must be unique.
/// </remarks>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class DomainEventNameAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}
