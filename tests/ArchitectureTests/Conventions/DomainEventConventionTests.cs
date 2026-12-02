using System.Reflection;
using SharedKernel.Events;
using Shouldly;

namespace ArchitectureTests.Conventions;

public class DomainEventConventionTests : BaseTest
{
    private static readonly Assembly[] AllAssemblies =
        [SharedKernelAssembly, DomainAssembly, ApplicationAssembly, InfrastructureAssembly, JobsAssembly, PresentationAssembly];

    private static readonly Type[] SimpleTypes =
        [typeof(string), typeof(Guid), typeof(DateTime), typeof(DateTimeOffset), typeof(DateOnly), typeof(TimeSpan), typeof(decimal)];

    private static readonly Type[] SimpleCollections = [typeof(IReadOnlyList<>), typeof(IReadOnlyCollection<>)];

    // The outbox only resolves the events of the Domain assembly.
    [Fact]
    public void DomainEvents_Should_LiveInDomain_AndBeSealed()
    {
        string[] misplaced = [.. AllAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(IsDomainEvent)
            .Where(type => type.Assembly != DomainAssembly || !type.IsSealed)
            .Select(type => type.FullName!)];

        misplaced.ShouldBeEmpty();
    }

    // A stable name keeps pending outbox messages deliverable when the class is renamed or moved.
    [Fact]
    public void DomainEvents_Should_HaveAUniqueStableName()
    {
        (Type Type, string? Name)[] events = [.. DomainEvents()
            .Select(type => (type, type.GetCustomAttribute<DomainEventNameAttribute>()?.Name))];

        events.Where(domainEvent => string.IsNullOrWhiteSpace(domainEvent.Name)).Select(domainEvent => domainEvent.Type.Name)
            .ShouldBeEmpty();
        events.GroupBy(domainEvent => domainEvent.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)
            .ShouldBeEmpty();
    }

    // Events are stored as JSON and read back by the outbox, maybe by another version of the application. A value
    // object or an entity serializes, but System.Text.Json cannot build it back (no public constructor), so every
    // message of such an event would become a dead letter: events carry plain values only.
    [Fact]
    public void DomainEvents_Should_CarryOnlySimpleSerializableValues()
    {
        string[] offending = [.. DomainEvents()
            .SelectMany(type => type.GetConstructors()
                .SelectMany(constructor => constructor.GetParameters())
                .Select(parameter => (Name: parameter.Name!, Type: parameter.ParameterType))
                .Concat(type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Select(property => (property.Name, Type: property.PropertyType)))
                .Where(member => !IsSimpleSerializable(member.Type))
                .Select(member => $"{type.Name}.{member.Name} ({member.Type.Name})"))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        offending.ShouldBeEmpty();
    }

    private static bool IsDomainEvent(Type type) =>
        type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IDomainEvent));

    private static IEnumerable<Type> DomainEvents() => DomainAssembly.GetTypes().Where(IsDomainEvent);

    // A simple value, or an array, IReadOnlyList<> or IReadOnlyCollection<> of simple values.
    private static bool IsSimpleSerializable(Type type) =>
        IsSimpleValue(type) || ElementType(type) is { } element && IsSimpleValue(element);

    private static Type? ElementType(Type type)
    {
        if (type.IsSZArray)
        {
            return type.GetElementType();
        }

        return type.IsGenericType && SimpleCollections.Contains(type.GetGenericTypeDefinition())
            ? type.GetGenericArguments()[0]
            : null;
    }

    // Primitives (but nint and nuint, which System.Text.Json does not support), string, Guid, dates and times,
    // decimal and enums, nullable or not.
    private static bool IsSimpleValue(Type type)
    {
        Type value = Nullable.GetUnderlyingType(type) ?? type;

        return value.IsPrimitive && value != typeof(nint) && value != typeof(nuint)
            || value.IsEnum
            || SimpleTypes.Contains(value);
    }
}
