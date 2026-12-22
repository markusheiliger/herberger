using Herberger.Platform.Persistence.Initialization;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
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

    /// <summary>The migration version for which <c>initialize</c> completed every step; null when it never did.</summary>
    Task<long?> GetInitializedVersionAsync(CancellationToken cancellationToken);

    Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken);
}

public sealed class DependencyReadinessProbe(PlatformDatabase database, ObjectStore objectStore) : IReadinessProbe
{
    public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
        MigrationRunner.GetAppliedVersionAsync(database.DataSource, cancellationToken);

    public Task<long?> GetInitializedVersionAsync(CancellationToken cancellationToken) =>
        database.ReadAsync(session => GetInitializedVersionQuery.ExecuteAsync(session, cancellationToken), cancellationToken);

    public Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken) =>
        objectStore.IsAvailableAsync(cancellationToken);
}

/// <summary>
/// Decides whether the Platform may serve requests: the database must be at exactly the migration version this
/// build ships, <c>initialize</c> must have recorded that every step succeeded for that version, and PostgreSQL and
/// the object store must be reachable (FR-035, FR-039).
/// </summary>
public sealed class ReadinessGate(IReadinessProbe probe) : IDisposable
{
    private static readonly TimeSpan _recheckInterval = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _initializationConfirmed;
    private long _lastCheckTicks;
    private ReadinessReport _last = new(ReadinessReport.Initializing, null);

    /// <summary>Whether completed initialization has been confirmed once; it cannot go back, so later requests skip the check.</summary>
    public bool InitializationConfirmed => _initializationConfirmed;

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        long? version;
        long? initialized = null;
        try
        {
            version = await probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
            if (version == MigrationRunner.LatestVersion)
            {
                initialized = await probe.GetInitializedVersionAsync(cancellationToken).ConfigureAwait(false);
            }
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

        // The migrations are only the first step; the marker is written after the last one.
        if (initialized != MigrationRunner.LatestVersion)
        {
            return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, "initialization"));
        }

        _initializationConfirmed = true;
        if (!await probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"));
        }

        return Remember(new ReadinessReport(ReadinessReport.Ready, null));
    }

    /// <summary>For ordinary requests: true once completed initialization is confirmed; otherwise re-checks at most once a second.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (_initializationConfirmed)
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
            if (!_initializationConfirmed && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= _recheckInterval.TotalMilliseconds)
            {
                await CheckAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _initializationConfirmed;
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
