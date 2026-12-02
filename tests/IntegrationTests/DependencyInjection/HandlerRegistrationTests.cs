using System.Reflection;
using Application.Abstractions.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.DependencyInjection;

/// <summary>
/// Resolves the handler of every command and query from the real container: exactly one, wrapped by the decorators in
/// their documented order (instrumentation, validation, then the transaction for commands).
/// </summary>
public sealed class HandlerRegistrationTests(IntegrationTestWebAppFactory factory) : BaseIntegrationTest(factory)
{
    private static readonly Assembly ApplicationAssembly = typeof(ICommand).Assembly;

    public static TheoryData<Type> Requests()
    {
        var data = new TheoryData<Type>();

        foreach (Type request in ApplicationAssembly.GetTypes()
                     .Where(type => type is { IsClass: true, IsAbstract: false } && HandlerInterfaceOf(type) is not null))
        {
            data.Add(request);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Requests))]
    public void Request_Should_HaveOneHandler_WrappedByTheDecorators(Type request)
    {
        // Arrange
        Type handlerInterface = HandlerInterfaceOf(request)!;
        Type implementation = ApplicationAssembly.GetTypes()
            .Single(type => type is { IsClass: true, IsGenericTypeDefinition: false } && type.IsAssignableTo(handlerInterface));
        using IServiceScope scope = Factory.Services.CreateScope();

        // Act
        object?[] handlers = [.. scope.ServiceProvider.GetServices(handlerInterface)];

        // Assert
        object handler = handlers.ShouldHaveSingleItem().ShouldNotBeNull();
        string[] decorators = handlerInterface.GetGenericTypeDefinition() == typeof(IQueryHandler<,>)
            ? ["InstrumentationDecorator", "ValidationDecorator"]
            : ["InstrumentationDecorator", "ValidationDecorator", "TransactionDecorator"];
        ChainOf(handler, handlerInterface).ShouldBe([.. decorators, implementation.Name]);
    }

    [Theory]
    [InlineData(typeof(ICommandHandler<UnhandledCommand>))]
    [InlineData(typeof(ICommandHandler<UnhandledCommandWithResponse, Guid>))]
    [InlineData(typeof(IQueryHandler<UnhandledQuery, Guid>))]
    public void Request_Should_HaveNoHandler_WhenNoneIsImplemented(Type handlerInterface)
    {
        // Arrange
        using IServiceScope scope = Factory.Services.CreateScope();

        // Act & Assert: reported as missing, not as a service that then fails with a circular dependency
        scope.ServiceProvider.GetRequiredService<IServiceProviderIsService>().IsService(handlerInterface).ShouldBeFalse();
        scope.ServiceProvider.GetService(handlerInterface).ShouldBeNull();
    }

    public sealed record UnhandledCommand : ICommand;

    public sealed record UnhandledCommandWithResponse : ICommand<Guid>;

    public sealed record UnhandledQuery : IQuery<Guid>;

    private static Type? HandlerInterfaceOf(Type request)
    {
        foreach (Type contract in request.GetInterfaces())
        {
            if (contract == typeof(ICommand))
            {
                return typeof(ICommandHandler<>).MakeGenericType(request);
            }

            if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(ICommand<>))
            {
                return typeof(ICommandHandler<,>).MakeGenericType(request, contract.GetGenericArguments()[0]);
            }

            if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IQuery<>))
            {
                return typeof(IQueryHandler<,>).MakeGenericType(request, contract.GetGenericArguments()[0]);
            }
        }

        return null;
    }

    // From the outermost decorator to the handler. A decorator is nested in the class that names it
    // (InstrumentationDecorator.CommandHandler<,>) and keeps what it wraps in a field of the same interface.
    private static IEnumerable<string> ChainOf(object handler, Type handlerInterface)
    {
        for (object? current = handler; current is not null; current = Wrapped(current, handlerInterface))
        {
            Type type = current.GetType();

            yield return type.IsGenericType ? type.DeclaringType!.Name : type.Name;
        }
    }

    private static object? Wrapped(object decorator, Type handlerInterface) =>
        decorator.GetType()
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
            .SingleOrDefault(field => field.FieldType == handlerInterface)
            ?.GetValue(decorator);
}
