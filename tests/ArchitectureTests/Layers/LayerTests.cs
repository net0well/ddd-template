using System.Reflection;
using Application.Abstractions.Data;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using NetArchTest.Rules;
using Serilog;
using Shouldly;

using TestResult = NetArchTest.Rules.TestResult;

namespace ArchitectureTests.Layers;

/// <summary>
/// Dependencies between the layers.
/// </summary>
/// <remarks>
/// No layer is named by hand: a layer is the assembly of its anchor type in <see cref="BaseTest"/>, and its root
/// namespace is that assembly's name, so the rules follow a rename of the projects (Orders.Infrastructure...). A rule
/// that would match nothing fails instead of passing: every rule checks that it selects some types, and that the
/// layers it forbids have their types in their root namespace.
/// </remarks>
public class LayerTests : BaseTest
{
    // Named through one of their types, so that a typo cannot turn a rule into a no-op.
    private static readonly string EntityFrameworkCore = typeof(DbContext).Namespace!;
    private static readonly string Hangfire = typeof(BackgroundJob).Namespace!;
    private static readonly string Serilog = typeof(Log).Namespace!;

    [Fact]
    public void SharedKernel_Should_NotDependOnAnyOtherLayer() =>
        ShouldNotDependOn(
            SharedKernelAssembly,
            [DomainAssembly, ApplicationAssembly, InfrastructureAssembly, JobsAssembly, PresentationAssembly]);

    [Fact]
    public void Domain_Should_OnlyDependOnSharedKernel() =>
        ShouldNotDependOn(
            DomainAssembly,
            [ApplicationAssembly, InfrastructureAssembly, JobsAssembly, PresentationAssembly],
            EntityFrameworkCore);

    [Fact]
    public void Application_Should_NotDependOnOuterLayersOrFrameworks() =>
        ShouldNotDependOn(
            ApplicationAssembly,
            [InfrastructureAssembly, JobsAssembly, PresentationAssembly],
            EntityFrameworkCore,
            Hangfire,
            Serilog);

    [Fact]
    public void Infrastructure_Should_NotDependOnJobsOrPresentation() =>
        ShouldNotDependOn(InfrastructureAssembly, [JobsAssembly, PresentationAssembly]);

    [Fact]
    public void Jobs_Should_NotDependOnInfrastructureOrPresentation() =>
        ShouldNotDependOn(JobsAssembly, [InfrastructureAssembly, PresentationAssembly], EntityFrameworkCore);

    // Program/DependencyInjection wire Infrastructure up; endpoints, filters, middleware and extensions must not
    // touch its types or EF Core.
    [Fact]
    public void Presentation_Should_UseInfrastructureOnlyForWiring() =>
        ShouldNotDependOn(
            Types.InAssembly(PresentationAssembly)
                .That()
                .ResideInNamespaceStartingWith($"{RootNamespaceOf(PresentationAssembly)}."),
            RootNamespaceOf(InfrastructureAssembly),
            EntityFrameworkCore);

    // Endpoints go through the handlers, which validate, save through the unit of work and write the outbox: the API
    // never loads or saves an aggregate itself.
    [Fact]
    public void Presentation_Should_NotUseRepositoriesOrTheUnitOfWork()
    {
        string[] repositories = [.. Types.InAssembly(DomainAssembly)
            .That()
            .AreInterfaces()
            .And()
            .HaveNameEndingWith("Repository", StringComparison.Ordinal)
            .GetTypes()
            .Select(repository => repository.FullName!)];

        repositories.ShouldNotBeEmpty();
        ShouldNotDependOn(Types.InAssembly(PresentationAssembly), [.. repositories, typeof(IUnitOfWork).FullName!]);
    }

    private static void ShouldNotDependOn(Assembly layer, Assembly[] otherLayers, params string[] frameworks) =>
        ShouldNotDependOn(Types.InAssembly(layer), [.. otherLayers.Select(RootNamespaceOf), .. frameworks]);

    private static void ShouldNotDependOn(Types selection, params string[] dependencies) =>
        Check(selection.GetTypes(), selection.ShouldNot().HaveDependencyOnAny(dependencies));

    private static void ShouldNotDependOn(PredicateList selection, params string[] dependencies) =>
        Check(selection.GetTypes(), selection.ShouldNot().HaveDependencyOnAny(dependencies));

    private static void Check(IEnumerable<Type> selection, ConditionList rule)
    {
        selection.ShouldNotBeEmpty("The rule selects no type, so it would pass whatever the code does.");

        TestResult result = rule.GetResult();

        result.IsSuccessful.ShouldBeTrue($"Offending types: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }

    // The .NET default: a project's namespaces start with its assembly's name. Checked, since a project renamed
    // without its namespaces (or the reverse) would leave the rules that forbid it matching nothing.
    private static string RootNamespaceOf(Assembly layer)
    {
        string root = layer.GetName().Name!;
        Type[] typesInRoot = [.. layer.GetTypes()
            .Where(type => type.Namespace == root || type.Namespace?.StartsWith($"{root}.", StringComparison.Ordinal) == true)];

        typesInRoot.ShouldNotBeEmpty($"No type of the {root} assembly lives in the {root} namespace.");

        return root;
    }
}
