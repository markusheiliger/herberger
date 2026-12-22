using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Storage;
using Npgsql;

namespace Herberger.Platform.Api.Readiness;

/// <summary>What <c>/health/ready</c> reports (contracts/operations.md § Readiness).</summary>
public sealed record ReadinessReport(string Status, string? Check)
{
    public const string Ready = "ready";
    public const string Initializing = "initializing";
    public const string InitializationFailed = "initialization-failed";
    public const string DependencyUnavailable = "dependency-unavailable";

    public bool IsReady => Status == Ready;
}

/// <summary>The checks readiness is built from; tests can replace them.</summary>
public interface IReadinessProbe
{
    /// <summary>The applied migration version; null when initialization has never run.</summary>
    Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken);

    Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken);
}

public sealed class DependencyReadinessProbe(NpgsqlDataSource dataSource, ObjectStore objectStore) : IReadinessProbe
{
    public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
        MigrationRunner.GetAppliedVersionAsync(dataSource, cancellationToken);

    public Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken) =>
        objectStore.IsAvailableAsync(cancellationToken);
}

/// <summary>
/// Decides whether the Platform may serve requests: the database must be at exactly the migration version this
/// build ships, and PostgreSQL and the object store must be reachable (FR-035, FR-039).
/// </summary>
public sealed class ReadinessGate(IReadinessProbe probe) : IDisposable
{
    private static readonly TimeSpan _recheckInterval = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _schemaConfirmed;
    private long _lastCheckTicks;
    private ReadinessReport _last = new(ReadinessReport.Initializing, null);

    /// <summary>Whether the schema has been confirmed once; it cannot go back, so later requests skip the check.</summary>
    public bool SchemaConfirmed => _schemaConfirmed;

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        long? version;
        try
        {
            version = await probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "postgres"));
        }

        if (version is null)
        {
            return Remember(new ReadinessReport(ReadinessReport.Initializing, "migrations"));
        }

        if (version != MigrationRunner.LatestVersion)
        {
            return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, "migrations"));
        }

        _schemaConfirmed = true;
        if (!await probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"));
        }

        return Remember(new ReadinessReport(ReadinessReport.Ready, null));
    }

    /// <summary>For ordinary requests: true once the schema is confirmed; otherwise re-checks at most once a second.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (_schemaConfirmed)
        {
            return true;
        }

        if (Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) < _recheckInterval.TotalMilliseconds)
        {
            return false;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_schemaConfirmed && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= _recheckInterval.TotalMilliseconds)
            {
                await CheckAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _schemaConfirmed;
    }

    public ReadinessReport Last => _last;

    public void Dispose() => _checking.Dispose();

    private ReadinessReport Remember(ReadinessReport report)
    {
        _last = report;
        Interlocked.Exchange(ref _lastCheckTicks, Environment.TickCount64);
        return report;
    }
}
