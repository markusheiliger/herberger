using Herberger.Platform.Api.Initialization;
using Herberger.Platform.Persistence.Club;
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
    Task<string> GetInitializationStateAsync(CancellationToken cancellationToken);

    /// <summary>The applied migration version; null when initialization has never run.</summary>
    Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken);

    Task<bool> IsClubInitializedAsync(CancellationToken cancellationToken);

    Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken);
}

public sealed class DependencyReadinessProbe(InitializationState initialization, PlatformDatabase database, ObjectStore objectStore) : IReadinessProbe
{
    public Task<string> GetInitializationStateAsync(CancellationToken cancellationToken) =>
        initialization.ReadAsync(cancellationToken);

    public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
        MigrationRunner.GetAppliedVersionAsync(database.DataSource, cancellationToken);

    public Task<bool> IsClubInitializedAsync(CancellationToken cancellationToken) =>
        ClubExistsQuery.ExecuteAsync(database, cancellationToken);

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
    private volatile bool _startupComplete;
    private long _lastCheckTicks;
    private ReadinessReport _last = new(ReadinessReport.Initializing, null);

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        var initialization = await probe.GetInitializationStateAsync(cancellationToken).ConfigureAwait(false);
        if (initialization != InitializationState.Succeeded)
        {
            _startupComplete = false;
            return Remember(initialization == InitializationState.InProgress
                ? new ReadinessReport(ReadinessReport.Initializing, "migrations")
                : new ReadinessReport(ReadinessReport.InitializationFailed, initialization));
        }

        try
        {
            var version = await probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                _startupComplete = false;
                return Remember(new ReadinessReport(ReadinessReport.Initializing, "migrations"));
            }

            if (version != MigrationRunner.LatestVersion)
            {
                _startupComplete = false;
                return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, "migrations"));
            }

            if (!await probe.IsClubInitializedAsync(cancellationToken).ConfigureAwait(false))
            {
                _startupComplete = false;
                return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, "club"));
            }
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "postgres"));
        }

        if (!await probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"));
        }

        _startupComplete = true;
        return Remember(new ReadinessReport(ReadinessReport.Ready, null));
    }

    /// <summary>After startup, individual operations handle dependency outages without blocking unrelated requests.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (_startupComplete)
        {
            return true;
        }

        if (Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) < _recheckInterval.TotalMilliseconds)
        {
            return _startupComplete;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_startupComplete && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= _recheckInterval.TotalMilliseconds)
            {
                await CheckAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _startupComplete;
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
