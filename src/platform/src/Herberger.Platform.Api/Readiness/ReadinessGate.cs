using System.Text.Json;
using Herberger.Platform.Api.Initialization;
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
public sealed class ReadinessGate(IReadinessProbe probe, IConfiguration configuration) : IDisposable
{
    private static readonly TimeSpan _recheckInterval = TimeSpan.FromSeconds(1);
    private readonly SemaphoreSlim _checking = new(1, 1);
    private volatile bool _opened;
    private readonly string? _bootstrapDirectory = configuration[BootstrapFiles.DirectoryKey];
    private readonly string? _startupId = configuration[BootstrapFiles.StartupIdKey];
    private long _lastCheckTicks;

    /// <summary>Runs every check now.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        if (CheckBootstrap() is { } bootstrap)
        {
            return Remember(bootstrap);
        }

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

        if (!await probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return Remember(new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store"));
        }

        if (CheckBootstrap() is { } changed)
        {
            return Remember(changed);
        }

        _opened = true;
        return Remember(new ReadinessReport(ReadinessReport.Ready, null));
    }

    /// <summary>Once opened, dependency errors belong to each operation; the startup marker is still mandatory.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (CheckBootstrap() is not null)
        {
            return false;
        }

        if (_opened)
        {
            return true;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_opened && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= _recheckInterval.TotalMilliseconds)
            {
                await CheckAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _opened && CheckBootstrap() is null;
    }

    public void Dispose() => _checking.Dispose();

    private ReadinessReport? CheckBootstrap()
    {
        if (_bootstrapDirectory is null && _startupId is null)
        {
            // Aspire waits for its separate init resource before starting the Platform.
            return null;
        }

        if (string.IsNullOrWhiteSpace(_bootstrapDirectory) || string.IsNullOrWhiteSpace(_startupId))
        {
            return new(ReadinessReport.DependencyUnavailable, "bootstrap");
        }

        try
        {
            var marker = BootstrapFiles.Read<StartupMarker>(_bootstrapDirectory, BootstrapFiles.Result);
            if (marker is null || string.IsNullOrWhiteSpace(marker.StartupId) || marker.WrittenAt == default
                || marker.State is not ("running" or "succeeded" or "failed" or "exited")
                || (marker.State == "failed" && string.IsNullOrWhiteSpace(marker.FailedStep)))
            {
                return new(ReadinessReport.DependencyUnavailable, "bootstrap");
            }

            return marker.StartupId != _startupId || marker.State == "running"
                ? new(ReadinessReport.Initializing, "bootstrap")
                : marker.State switch
                {
                    "succeeded" => null,
                    "failed" => new(ReadinessReport.InitializationFailed, marker.FailedStep),
                    _ => new(ReadinessReport.InitializationFailed, "bootstrap"),
                };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(ReadinessReport.Initializing, "bootstrap");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
    }

    private ReadinessReport Remember(ReadinessReport report)
    {
        Interlocked.Exchange(ref _lastCheckTicks, Environment.TickCount64);
        return report;
    }
}
