using System.Reflection;
using System.Text.Json;
using Domain.Users;
using SharedKernel.DependencyInjection;
using SharedKernel.Events;

namespace Infrastructure.Outbox;

/// <summary>
/// Serializes domain events for the outbox. Types are resolved from a registry of the Domain assembly, never
/// from arbitrary type names stored in the database.
/// </summary>
/// <remarks>
/// An event is stored under its <see cref="DomainEventNameAttribute"/> name when it has one, otherwise under its
/// full type name. Both are accepted when reading, so messages written before a name was given still resolve.
/// </remarks>
internal sealed class DomainEventSerializer : IInjectSingleton
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<Type, string> _namesByType = [];
    private readonly Dictionary<string, Type> _typesByName = new(StringComparer.Ordinal);

    public DomainEventSerializer()
    {
        foreach (Type type in typeof(User).Assembly.GetTypes()
                     .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IDomainEvent))))
        {
            string name = type.GetCustomAttribute<DomainEventNameAttribute>()?.Name ?? type.FullName!;

            if (!_typesByName.TryAdd(name, type))
            {
                throw new InvalidOperationException(
                    $"The domain event name '{name}' is used by both {_typesByName[name].FullName} and {type.FullName}.");
            }

            _typesByName.TryAdd(type.FullName!, type);
            _namesByType[type] = name;
        }
    }

    public (string Type, string Content) Serialize(IDomainEvent domainEvent)
    {
        Type type = domainEvent.GetType();

        return (
            _namesByType.TryGetValue(type, out string? name) ? name : type.FullName!,
            JsonSerializer.Serialize(domainEvent, type, Options));
    }

    /// <returns><see langword="null"/> when the type is unknown (renamed or removed event).</returns>
    /// <exception cref="JsonException">The content does not match the type.</exception>
    public IDomainEvent? Deserialize(string type, string content) =>
        _typesByName.TryGetValue(type, out Type? eventType)
            ? (IDomainEvent?)JsonSerializer.Deserialize(content, eventType, Options)
            : null;
}
