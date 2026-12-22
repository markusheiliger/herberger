using Herberger.Platform.Api.Readiness;
using Herberger.Platform.Persistence.Migrations;

namespace Herberger.Platform.UnitTests.Readiness;

/// <summary>Readiness needs durable evidence that every initialization step succeeded (FR-035, FR-039).</summary>
public sealed class ReadinessGateTests
{
    [Fact]
    public async Task Migrated_schema_without_the_completion_record_is_initialization_failed_and_serves_nothing()
    {
        var probe = new FakeProbe { Initialized = null };
        using var gate = new ReadinessGate(probe);

        var report = await gate.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new ReadinessReport(ReadinessReport.InitializationFailed, "initialization"), report);
        Assert.False(gate.InitializationConfirmed);
        Assert.False(await gate.AllowsRequestsAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Completion_record_for_an_older_version_is_initialization_failed()
    {
        var probe = new FakeProbe { Initialized = MigrationRunner.LatestVersion - 1 };
        using var gate = new ReadinessGate(probe);

        var report = await gate.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(ReadinessReport.InitializationFailed, report.Status);
        Assert.False(gate.InitializationConfirmed);
    }

    [Fact]
    public async Task Unavailable_object_store_on_the_first_check_is_not_ready_and_recovers_later()
    {
        var probe = new FakeProbe { ObjectStoreAvailable = false };
        using var gate = new ReadinessGate(probe);

        var first = await gate.CheckAsync(TestContext.Current.CancellationToken);
        probe.ObjectStoreAvailable = true;
        var second = await gate.CheckAsync(TestContext.Current.CancellationToken);

        Assert.Equal(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"), first);
        Assert.False(first.IsReady);
        Assert.True(second.IsReady);
    }

    [Fact]
    public async Task Completed_initialization_with_available_dependencies_is_ready()
    {
        using var gate = new ReadinessGate(new FakeProbe());

        var report = await gate.CheckAsync(TestContext.Current.CancellationToken);

        Assert.True(report.IsReady);
        Assert.True(gate.InitializationConfirmed);
        Assert.True(await gate.AllowsRequestsAsync(TestContext.Current.CancellationToken));
    }

    private sealed class FakeProbe : IReadinessProbe
    {
        public long? Applied { get; set; } = MigrationRunner.LatestVersion;

        public long? Initialized { get; set; } = MigrationRunner.LatestVersion;

        public bool ObjectStoreAvailable { get; set; } = true;

        public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) => Task.FromResult(Applied);

        public Task<long?> GetInitializedVersionAsync(CancellationToken cancellationToken) => Task.FromResult(Initialized);

        public Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken) => Task.FromResult(ObjectStoreAvailable);
    }
}
