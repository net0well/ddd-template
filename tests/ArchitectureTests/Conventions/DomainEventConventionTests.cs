using System.Reflection;
using SharedKernel.Events;
using Shouldly;

namespace ArchitectureTests.Conventions;

public class DomainEventConventionTests : BaseTest
{
    private static readonly Assembly[] AllAssemblies =
        [SharedKernelAssembly, DomainAssembly, ApplicationAssembly, InfrastructureAssembly, JobsAssembly, PresentationAssembly];

    // The outbox only resolves the events of the Domain assembly.
    [Fact]
    public void DomainEvents_Should_LiveInDomain_AndBeSealed()
    {
        string[] misplaced = [.. AllAssemblies
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IDomainEvent)))
            .Where(type => type.Assembly != DomainAssembly || !type.IsSealed)
            .Select(type => type.FullName!)];

        misplaced.ShouldBeEmpty();
    }

    // A stable name keeps pending outbox messages deliverable when the class is renamed or moved.
    [Fact]
    public void DomainEvents_Should_HaveAUniqueStableName()
    {
        (Type Type, string? Name)[] events = [.. DomainAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IDomainEvent)))
            .Select(type => (type, type.GetCustomAttribute<DomainEventNameAttribute>()?.Name))];

        events.Where(domainEvent => string.IsNullOrWhiteSpace(domainEvent.Name)).Select(domainEvent => domainEvent.Type.Name)
            .ShouldBeEmpty();
        events.GroupBy(domainEvent => domainEvent.Name, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key)
            .ShouldBeEmpty();
    }
}
