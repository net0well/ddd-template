using System.Reflection;
using Application.Abstractions.Messaging;
using NetArchTest.Rules;
using SharedKernel.DependencyInjection;
using SharedKernel.Primitives;
using Shouldly;

using TestResult = NetArchTest.Rules.TestResult;

namespace ArchitectureTests.Conventions;

public class ConventionTests : BaseTest
{
    private static readonly Type[] InjectionMarkers = [typeof(IInjectScoped), typeof(IInjectTransient), typeof(IInjectSingleton)];

    // Declared in Domain, next to the aggregate, and named after it: I{Aggregates}Repository.
    [Fact]
    public void RepositoryInterfaces_Should_LiveInDomain_AndFollowTheNamingConvention()
    {
        Type[] repositories = [.. AllTypes().Where(type => type.IsInterface && IsRepository(type))];

        repositories.ShouldNotBeEmpty();
        repositories.ShouldAllBe(type => type.Assembly == DomainAssembly && type.Name.StartsWith('I'));
    }

    // No generic repository: each one offers only what the use cases of its aggregate need.
    [Fact]
    public void Repositories_Should_NotBeGeneric()
    {
        string[] generic = [.. AllTypes().Where(type => IsRepository(type) && type.IsGenericType).Select(type => type.Name)];

        generic.ShouldBeEmpty();
    }

    // A repository loads and stores whole aggregates: it deals only in aggregate roots, never in the entities inside
    // them, and stores a single root, which no other repository stores.
    [Fact]
    public void Repositories_Should_EachStoreOneAggregateRoot()
    {
        Type[] repositories = [.. DomainRepositories()];

        repositories.SelectMany(EntitiesIn).ShouldAllBe(type => type.IsAssignableTo(typeof(AggregateRoot)));

        Type[][] stored = [.. repositories.Select(repository => StoredBy(repository).ToArray())];
        stored.ShouldAllBe(roots => roots.Length == 1);
        stored.SelectMany(roots => roots).ShouldBeUnique();
    }

    [Fact]
    public void Repositories_Should_BeImplementedOnce_ByAnInternalSealedClass_InInfrastructure()
    {
        Type[] implementations = [.. AllTypes().Where(type => type is { IsClass: true, IsAbstract: false } && IsRepository(type))];

        implementations.ShouldAllBe(type => type.Assembly == InfrastructureAssembly && type.IsSealed && !type.IsPublic);
        DomainRepositories().ShouldAllBe(repository => implementations.Count(type => type.IsAssignableTo(repository)) == 1);
    }

    [Fact]
    public void Handlers_Should_BeInternalSealed()
    {
        TestResult result = Types.InAssembly(ApplicationAssembly)
            .That()
            .ImplementInterface(typeof(ICommandHandler<>))
            .Or()
            .ImplementInterface(typeof(ICommandHandler<,>))
            .Or()
            .ImplementInterface(typeof(IQueryHandler<,>))
            .Should()
            .BeSealed()
            .And()
            .NotBePublic()
            .GetResult();

        result.IsSuccessful.ShouldBeTrue($"Offending types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    [Fact]
    public void InjectableClasses_Should_DeclareASingleLifetime()
    {
        Type[] conflicting = [.. AllAssemblies()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(type => type.IsClass && InjectionMarkers.Count(marker => type.IsAssignableTo(marker)) > 1)];

        conflicting.ShouldBeEmpty();
    }

    [Fact]
    public void Aggregates_Should_NotExposePublicSetters()
    {
        string[] publicSetters = [.. DomainAssembly.GetTypes()
            .Where(type => type.IsAssignableTo(typeof(Entity)) && !type.IsAbstract)
            .SelectMany(type => type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            .Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => $"{property.DeclaringType!.Name}.{property.Name}")];

        publicSetters.ShouldBeEmpty();
    }

    private static Assembly[] AllAssemblies() =>
        [SharedKernelAssembly, DomainAssembly, ApplicationAssembly, InfrastructureAssembly, JobsAssembly, PresentationAssembly];

    private static IEnumerable<Type> AllTypes() => AllAssemblies().SelectMany(assembly => assembly.GetTypes());

    // By name, ignoring a generic arity (IRepository`1).
    private static bool IsRepository(Type type) =>
        type.Name.Split('`')[0].EndsWith("Repository", StringComparison.Ordinal);

    private static IEnumerable<Type> DomainRepositories() =>
        DomainAssembly.GetTypes().Where(type => type.IsInterface && IsRepository(type));

    // Entities a repository takes or returns, also inside Task<>, IReadOnlyList<>, PagedList<>...
    private static IEnumerable<Type> EntitiesIn(Type repository) =>
        repository.GetMethods()
            .SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType))
            .SelectMany(Unwrap)
            .Where(type => type.IsAssignableTo(typeof(Entity)));

    // The root a repository stores is the one its methods take (Add, Remove).
    private static IEnumerable<Type> StoredBy(Type repository) =>
        repository.GetMethods()
            .SelectMany(method => method.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .Where(type => type.IsAssignableTo(typeof(Entity)))
            .Distinct();

    private static IEnumerable<Type> Unwrap(Type type) =>
        type.IsGenericType ? type.GetGenericArguments().SelectMany(Unwrap) : [type];
}
