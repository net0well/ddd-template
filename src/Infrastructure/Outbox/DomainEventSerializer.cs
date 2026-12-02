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
    // Strict reading: content written before an event changed shape (a property renamed or removed) fails instead
    // of being delivered with a default value, such as Guid.Empty for an id. Unknown properties are still ignored,
    // so removing a property from an event keeps the pending messages readable.
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private readonly Dictionary<Type, string> _namesByType = [];
    private readonly Dictionary<string, Type> _typesByName = new(StringComparer.Ordinal);

    /// <summary>Knows the events of the Domain assembly.</summary>
    public DomainEventSerializer()
        : this([typeof(User).Assembly])
    {
    }

    /// <summary>Knows the events of the given assemblies; tests add their own events this way.</summary>
    internal DomainEventSerializer(IEnumerable<Assembly> assemblies)
    {
        foreach (Type type in assemblies
                     .SelectMany(assembly => assembly.GetTypes())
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

    /// <returns>
    /// <see langword="null"/> when the type is unknown: removed, or added by a newer version of the application.
    /// </returns>
    /// <exception cref="JsonException">The content does not match the type, or lacks one of its values.</exception>
    /// <exception cref="NotSupportedException">The type cannot be built from JSON (no usable constructor).</exception>
    /// <exception cref="InvalidOperationException">The constructor of the type does not match its properties.</exception>
    public IDomainEvent? Deserialize(string type, string content)
    {
        if (!_typesByName.TryGetValue(type, out Type? eventType))
        {
            return null;
        }

        return (IDomainEvent?)JsonSerializer.Deserialize(content, eventType, Options)
            ?? throw new JsonException($"The content of a '{type}' event is null.");
    }
}
