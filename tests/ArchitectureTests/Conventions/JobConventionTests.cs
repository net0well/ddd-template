using System.Reflection;
using Hangfire;
using Jobs.Abstractions;
using Shouldly;

namespace ArchitectureTests.Conventions;

public class JobConventionTests : BaseTest
{
    // A job rejected for good (invalid input, broken rule) fails the same way on every attempt.
    [Fact]
    public void AutomaticRetries_Should_ExcludePermanentFailures()
    {
        Type[] types = JobsAssembly.GetTypes();

        IEnumerable<(string Owner, AutomaticRetryAttribute Retry)> declarations = types
            .SelectMany(type => type.GetCustomAttributes<AutomaticRetryAttribute>(inherit: false).Select(retry => (type.Name, retry)))
            .Concat(types
                .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                .SelectMany(method => method.GetCustomAttributes<AutomaticRetryAttribute>(inherit: false)
                    .Select(retry => ($"{method.DeclaringType!.Name}.{method.Name}", retry))));

        string[] retryingPermanentFailures = [.. declarations
            .Where(declaration => declaration.Retry.ExceptOn?.Contains(typeof(PermanentJobFailureException)) != true)
            .Select(declaration => declaration.Owner)];

        declarations.ShouldNotBeEmpty();
        retryingPermanentFailures.ShouldBeEmpty();
    }

    // Without its own [AutomaticRetry], a recurring job falls back to Hangfire's global filter, which retries everything.
    [Fact]
    public void RecurringJobs_Should_DeclareTheirRetries()
    {
        string[] withoutRetryPolicy = [.. JobsAssembly.GetTypes()
            .Where(type => type is { IsClass: true, IsAbstract: false } && type.IsAssignableTo(typeof(IRecurringJob)))
            .Where(type => type.GetCustomAttribute<AutomaticRetryAttribute>(inherit: false) is null)
            .Select(type => type.Name)];

        withoutRetryPolicy.ShouldBeEmpty();
    }
}
