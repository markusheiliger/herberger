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
    /// <summary>The applied migration version; null when initialization has never run.</summary>
    Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken);

    Task<BootstrapState?> GetBootstrapStateAsync(CancellationToken cancellationToken);

    Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken);
}

public sealed class DependencyReadinessProbe(PlatformDatabase database, ObjectStore objectStore) : IReadinessProbe
{
    public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
        MigrationRunner.GetAppliedVersionAsync(database.DataSource, cancellationToken);

    public Task<BootstrapState?> GetBootstrapStateAsync(CancellationToken cancellationToken) =>
        database.ReadAsync(session => InitializedVersionQuery.ExecuteAsync(session, cancellationToken), cancellationToken);

    public async Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            return await objectStore.IsAvailableAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }
}

/// <summary>
/// Decides whether the Platform may serve requests: the database must be at exactly the migration version this
/// build ships, and PostgreSQL and the object store must be reachable (FR-035, FR-039).
/// </summary>
public sealed class ReadinessGate(IReadinessProbe probe) : IDisposable
{
    private static readonly TimeSpan _recheckInterval = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _initialized;
    private long _lastCheckTicks = Environment.TickCount64 - (long)_recheckInterval.TotalMilliseconds;
    private ReadinessReport _last = new(ReadinessReport.Initializing, null);

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        if (InitializationStatusFile.Read() is { } process)
        {
            _initialized = false;
            return Remember(process);
        }

        long? initializedVersion;
        try
        {
            var version = await probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                _initialized = false;
                return Remember(new ReadinessReport(ReadinessReport.Initializing, "migrations"));
            }

            if (version != MigrationRunner.LatestVersion)
            {
                _initialized = false;
                return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, "migrations"));
            }

            var bootstrap = await probe.GetBootstrapStateAsync(cancellationToken).ConfigureAwait(false);
            initializedVersion = bootstrap?.Version;
            if (initializedVersion != version)
            {
                _initialized = false;
                if (bootstrap?.FailedStep is { } failedStep)
                {
                    return Remember(new ReadinessReport(ReadinessReport.InitializationFailed, failedStep));
                }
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

        if (initializedVersion != MigrationRunner.LatestVersion)
        {
            return Remember(new ReadinessReport(ReadinessReport.Initializing, "bootstrap"));
        }

        var report = InitializationStatusFile.Read() ?? new ReadinessReport(ReadinessReport.Ready, null);
        _initialized = report.IsReady;
        return Remember(report);
    }

    /// <summary>Once initialized, operations handle dependency failures; until then ordinary requests wait.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (_initialized && InitializationStatusFile.Read() is null)
        {
            return true;
        }

        if (_initialized)
        {
            _initialized = false;
        }

        if (Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) < _recheckInterval.TotalMilliseconds)
        {
            return false;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_initialized && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= _recheckInterval.TotalMilliseconds)
            {
                await CheckAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _initialized;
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
