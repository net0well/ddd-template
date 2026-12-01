using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using NetArchTest.Rules;
using SharedKernel.Events;
using SharedKernel.Persistence;
using Shouldly;

using TestResult = NetArchTest.Rules.TestResult;

namespace ArchitectureTests.Conventions;

public class CqrsConventionTests : BaseTest
{
    private static readonly Type[] RequestInterfaces = [typeof(ICommand), typeof(ICommand<>), typeof(IQuery<>)];

    // A query reads; writing belongs to commands, which get validation, the transaction and the outbox.
    [Fact]
    public void QueryHandlers_Should_NotDependOnTheWriteSide()
    {
        string[] writeSide = [typeof(IUnitOfWork).FullName!, .. DomainAssembly.GetTypes()
            .Where(type => type.IsInterface && type.IsAssignableTo(typeof(IWritableRepository)))
            .Select(type => type.FullName!)];

        TestResult result = Types.InAssembly(ApplicationAssembly)
            .That()
            .ImplementInterface(typeof(IQueryHandler<,>))
            .ShouldNot()
            .HaveDependencyOnAny(writeSide)
            .GetResult();

        result.IsSuccessful.ShouldBeTrue($"Offending types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    // A request without a handler is only found at runtime, as a 500; this finds it in the build.
    [Fact]
    public void EveryCommandAndQuery_Should_HaveExactlyOneHandler()
    {
        Type[] types = ApplicationAssembly.GetTypes();

        string[] withoutOneHandler = [.. types
            .Where(IsRequest)
            .Where(request => types.Count(type => HandlesRequest(type, request)) != 1)
            .Select(request => request.Name)];

        withoutOneHandler.ShouldBeEmpty();
    }

    [Fact]
    public void CommandsAndQueries_Should_BeSealed()
    {
        string[] notSealed = [.. ApplicationAssembly.GetTypes()
            .Where(type => IsRequest(type) && !type.IsSealed)
            .Select(type => type.Name)];

        notSealed.ShouldBeEmpty();
    }

    [Fact]
    public void DomainEventHandlers_Should_BeInternalSealed()
    {
        TestResult result = Types.InAssembly(ApplicationAssembly)
            .That()
            .ImplementInterface(typeof(IDomainEventHandler<>))
            .Should()
            .BeSealed()
            .And()
            .NotBePublic()
            .GetResult();

        result.IsSuccessful.ShouldBeTrue($"Offending types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    private static bool IsRequest(Type type) =>
        type is { IsClass: true, IsAbstract: false } &&
        type.GetInterfaces().Any(contract => RequestInterfaces.Contains(contract.IsGenericType ? contract.GetGenericTypeDefinition() : contract));

    private static bool HandlesRequest(Type type, Type request) =>
        type is { IsClass: true, IsAbstract: false, IsGenericTypeDefinition: false } &&
        type.GetInterfaces().Any(contract =>
            contract.IsGenericType &&
            contract.GetGenericTypeDefinition() is var definition &&
            (definition == typeof(ICommandHandler<>) || definition == typeof(ICommandHandler<,>) || definition == typeof(IQueryHandler<,>)) &&
            contract.GetGenericArguments()[0] == request);
}
