using System.Globalization;
using Application.Abstractions.Decorators;
using Application.Abstractions.DependencyInjection;
using Application.Abstractions.Diagnostics;
using Application.Abstractions.Messaging;
using Domain.Users;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SharedKernel.Events;

namespace Application;

public static class DependencyInjection
{
    /// <summary>Culture of the validation messages, whatever the culture of the server or of the request.</summary>
    public const string ValidationCulture = "pt-BR";

    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
            .AddClasses(classes => classes.AssignableTo(typeof(IQueryHandler<,>)).Where(IsNotOpenGeneric), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<>)).Where(IsNotOpenGeneric), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime()
            .AddClasses(classes => classes.AssignableTo(typeof(ICommandHandler<,>)).Where(IsNotOpenGeneric), publicOnly: false)
                .AsImplementedInterfaces()
                .WithScopedLifetime());

        // Each Decorate wraps the previous registration, so the resulting pipeline is
        // Instrumentation → Validation → Transaction → handler.
        services.Decorate(typeof(ICommandHandler<,>), typeof(TransactionDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(TransactionDecorator.CommandBaseHandler<>));

        services.Decorate(typeof(ICommandHandler<,>), typeof(ValidationDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(ValidationDecorator.CommandBaseHandler<>));
        services.Decorate(typeof(IQueryHandler<,>), typeof(ValidationDecorator.QueryHandler<,>));

        services.Decorate(typeof(ICommandHandler<,>), typeof(InstrumentationDecorator.CommandHandler<,>));
        services.Decorate(typeof(ICommandHandler<>), typeof(InstrumentationDecorator.CommandBaseHandler<>));
        services.Decorate(typeof(IQueryHandler<,>), typeof(InstrumentationDecorator.QueryHandler<,>));

        // IMeterFactory is registered by every .NET host.
        services.TryAddSingleton<ApplicationMetrics>();

        services.Scan(scan => scan.FromAssembliesOf(typeof(DependencyInjection))
            .AddClasses(classes => classes.AssignableTo(typeof(IDomainEventHandler<>)), publicOnly: false)
            .AsImplementedInterfaces()
            .WithScopedLifetime());

        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly, includeInternalTypes: true);

        // FluentValidation picks the language of its messages from the current UI culture, so the same request
        // would be answered in Portuguese on a developer machine and in English in a container. Fixed instead.
        ValidatorOptions.Global.LanguageManager.Culture = CultureInfo.GetCultureInfo(ValidationCulture);

        // IInject* classes of Application and Domain (domain services; Domain has no DI of its own).
        services.AddInjectableServices(typeof(DependencyInjection).Assembly, typeof(User).Assembly);

        return services;
    }

    // The decorators implement the handler interfaces as open generics. Scanned as handlers, they would be registered
    // for every command and query: one command would get four handlers, and one without a handler would get a
    // circular dependency instead of a missing service.
    private static bool IsNotOpenGeneric(Type type) => !type.IsGenericTypeDefinition;
}
