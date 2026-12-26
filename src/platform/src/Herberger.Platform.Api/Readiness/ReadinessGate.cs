using System.Net;
using System.Net.Sockets;
using Amazon.Runtime;
using Herberger.Platform.Api.Initialization;
using Herberger.Platform.Api.Problems;
using Herberger.Platform.Persistence.Club;
using Herberger.Platform.Persistence.Migrations;
using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Storage;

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

public sealed partial class DependencyReadinessProbe(
    PlatformDatabase database, ObjectStore objectStore, ILogger<DependencyReadinessProbe> logger) : IReadinessProbe
{
    public Task<long?> GetAppliedVersionAsync(CancellationToken cancellationToken) =>
        MigrationRunner.GetAppliedVersionAsync(database.DataSource, cancellationToken);

    public Task<BootstrapState?> GetBootstrapStateAsync(CancellationToken cancellationToken) =>
        database.ReadAsync(session => InitializedVersionQuery.ExecuteAsync(session, cancellationToken), cancellationToken);

    public async Task<bool> IsObjectStoreAvailableAsync(CancellationToken cancellationToken)
    {
        try
        {
            await objectStore.ProbeAvailabilityAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (DescribeStorageOutage(ex) is { } reason)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogObjectStoreUnavailable(logger, reason);
            return false;
        }
    }

    private static string? DescribeStorageOutage(Exception exception) => exception switch
    {
        TimeoutException => "probe timed out",
        SocketException socket => $"socket error {socket.SocketErrorCode}",
        HttpRequestException
        {
            HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError or HttpRequestError.ResponseEnded
        } http =>
            $"transport error {http.HttpRequestError}",
        AmazonServiceException
        {
            StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
            or HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or (>= HttpStatusCode.InternalServerError and < (HttpStatusCode)600)
        } aws =>
            $"HTTP {(int)aws.StatusCode}",
        AmazonServiceException { StatusCode: 0, InnerException: { } inner } => DescribeStorageOutage(inner),
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "The object-store readiness probe failed: {Reason}")]
    private static partial void LogObjectStoreUnavailable(ILogger logger, string reason);
}

/// <summary>
/// Decides whether the Platform may serve requests: the database must be at exactly the migration version this
/// build ships, and PostgreSQL and the object store must be reachable (FR-035, FR-039).
/// </summary>
public sealed partial class ReadinessGate : IDisposable
{
    private static readonly TimeSpan _recheckInterval = TimeSpan.FromSeconds(1);
    private readonly IReadinessProbe _probe;
    private readonly ILogger<ReadinessGate> _logger;
    private readonly Func<ReadinessReport?> _readInitializationStatus;
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _initialized;
    private long _lastCheckTicks = Environment.TickCount64 - (long)_recheckInterval.TotalMilliseconds;
    private ReadinessReport _last = new(ReadinessReport.Initializing, null);

    public ReadinessGate(IReadinessProbe probe, ILogger<ReadinessGate> logger)
        : this(probe, logger, () => InitializationStatusFile.Read(logger))
    {
    }

    internal ReadinessGate(IReadinessProbe probe, ILogger<ReadinessGate> logger, Func<ReadinessReport?> readInitializationStatus)
    {
        _probe = probe;
        _logger = logger;
        _readInitializationStatus = readInitializationStatus;
    }

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        if (_readInitializationStatus() is { } process)
        {
            _initialized = false;
            return Remember(process);
        }

        long? initializedVersion;
        try
        {
            var version = await _probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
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

            var bootstrap = await _probe.GetBootstrapStateAsync(cancellationToken).ConfigureAwait(false);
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
        catch (Exception ex) when (PostgresOutage.Describe(ex) is { } reason)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LogPostgresUnavailable(_logger, reason);
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "postgres"));
        }

        bool storageAvailable;
        try
        {
            storageAvailable = await _probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            throw StorageRequestException.Sanitize("Object-store readiness probe", ex, cancellationToken, classifyOutage: false);
        }

        if (!storageAvailable)
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"));
        }

        if (initializedVersion != MigrationRunner.LatestVersion)
        {
            return Remember(new ReadinessReport(ReadinessReport.Initializing, "bootstrap"));
        }

        var report = _readInitializationStatus() ?? new ReadinessReport(ReadinessReport.Ready, null);
        _initialized = report.IsReady;
        return Remember(report);
    }

    /// <summary>Once initialized, operations handle dependency failures; until then ordinary requests wait.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        // Throttle dependency probes, not bootstrap marker reads: the marker can change between requests.
        if (_readInitializationStatus() is { } report)
        {
            _initialized = false;
            Remember(report);
            return false;
        }

        if (_initialized)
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "The PostgreSQL readiness probe failed: {Reason}")]
    private static partial void LogPostgresUnavailable(ILogger logger, string reason);

    private ReadinessReport Remember(ReadinessReport report)
    {
        _last = report;
        Interlocked.Exchange(ref _lastCheckTicks, Environment.TickCount64);
        return report;
    }
}
