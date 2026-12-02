using Hangfire.PostgreSql;
using Jobs;
using JobsRegistration = Jobs.DependencyInjection;

namespace IntegrationTests.Jobs;

/// <summary>
/// The timeouts of the Hangfire storage only show with jobs that run for minutes or workers that crash, too slow for
/// a test: these tests check the configured values instead.
/// </summary>
public sealed class JobStorageOptionsTests
{
    [Fact]
    public void CreateStorageOptions_Should_SlideTheInvisibilityTimeout_WhileAJobRuns()
    {
        // Act
        PostgreSqlStorageOptions storage = JobsRegistration.CreateStorageOptions(new JobsOptions());

        // Assert: the worker keeps its job invisible to the others however long it runs; the job of a crashed worker
        // becomes visible again after 5 minutes (the default: 30 minutes, not sliding)
        storage.UseSlidingInvisibilityTimeout.ShouldBeTrue();
        storage.InvisibilityTimeout.ShouldBe(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void CreateStorageOptions_Should_TakeOverADistributedLock_AfterTenMinutes()
    {
        // Act
        PostgreSqlStorageOptions storage = JobsRegistration.CreateStorageOptions(new JobsOptions());

        // Assert: the bound of JobBase's no-overlap guarantee (a lock held longer is taken to be abandoned)
        storage.DistributedLockTimeout.ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Fact]
    public void CreateStorageOptions_Should_UseTheJobsSettings()
    {
        // Arrange
        var options = new JobsOptions
        {
            Schema = "jobs",
            PrepareSchemaIfNecessary = false,
            Server = new JobsServerOptions { QueuePollIntervalInSeconds = 3 }
        };

        // Act
        PostgreSqlStorageOptions storage = JobsRegistration.CreateStorageOptions(options);

        // Assert
        storage.SchemaName.ShouldBe("jobs");
        storage.PrepareSchemaIfNecessary.ShouldBeFalse();
        storage.QueuePollInterval.ShouldBe(TimeSpan.FromSeconds(3));
    }
}
