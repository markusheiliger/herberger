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
/// Opens the gate only after the current startup succeeds and both dependencies pass their probes.
/// After opening, dependency outages are handled by affected operations, but bootstrap is still checked.
/// </summary>
public sealed class ReadinessGate(IReadinessProbe probe, IConfiguration configuration, IHostEnvironment environment) : IDisposable
{
    private readonly SemaphoreSlim _checking = new(1, 1);
    private readonly string? _directory = StartupMarker.GetDirectory(configuration, environment);
    private readonly string? _startupId = configuration["Herberger:Bootstrap:StartupId"];
    private volatile bool _opened;
    private long _lastCheckTicks;

    /// <summary>Checks bootstrap first, then the schema and dependencies for the readiness report.</summary>
    public async Task<ReadinessReport> CheckAsync(CancellationToken cancellationToken)
    {
        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await CheckCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _checking.Release();
        }
    }

    private async Task<ReadinessReport> CheckCoreAsync(CancellationToken cancellationToken)
    {
        if (await CheckBootstrapAsync(cancellationToken).ConfigureAwait(false) is { } bootstrap)
        {
            _opened = false;
            return bootstrap;
        }

        Interlocked.Exchange(ref _lastCheckTicks, Environment.TickCount64);
        long? version;
        try
        {
            version = await probe.GetAppliedVersionAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "postgres");
        }

        if (version is null)
        {
            _opened = false;
            return new ReadinessReport(ReadinessReport.Initializing, "migrations");
        }

        if (version != MigrationRunner.LatestVersion)
        {
            _opened = false;
            return new ReadinessReport(ReadinessReport.InitializationFailed, "migrations");
        }

        if (!await probe.IsObjectStoreAvailableAsync(cancellationToken).ConfigureAwait(false))
        {
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "object-store");
        }

        _opened = true;
        return new ReadinessReport(ReadinessReport.Ready, null);
    }

    /// <summary>Rechecks the startup marker for ordinary requests, even after the gate has opened.</summary>
    public async Task<bool> AllowsRequestsAsync(CancellationToken cancellationToken)
    {
        if (await CheckBootstrapAsync(cancellationToken).ConfigureAwait(false) is not null)
        {
            _opened = false;
            return false;
        }

        if (_opened)
        {
            return true;
        }

        if (Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) < 1_000)
        {
            return false;
        }

        await _checking.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_opened && Environment.TickCount64 - Interlocked.Read(ref _lastCheckTicks) >= 1_000)
            {
                await CheckCoreAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _checking.Release();
        }

        return _opened;
    }

    public void Dispose() => _checking.Dispose();

    private async Task<ReadinessReport?> CheckBootstrapAsync(CancellationToken cancellationToken)
    {
        if (_directory is null)
        {
            // Aspire waits for its separate initialization process before starting the Platform.
            return null;
        }

        try
        {
            var marker = await StartupMarker.ReadAsync(Path.Combine(_directory, StartupMarker.ResultFile), cancellationToken).ConfigureAwait(false);
            if (marker.StartupId != _startupId || marker.State == StartupMarker.Running)
            {
                return new ReadinessReport(ReadinessReport.Initializing, "bootstrap");
            }

            return marker.State == StartupMarker.Succeeded
                ? null
                : new ReadinessReport(ReadinessReport.InitializationFailed, marker.FailedStep ?? "bootstrap");
        }
        catch (FileNotFoundException)
        {
            return new ReadinessReport(ReadinessReport.Initializing, "bootstrap");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new ReadinessReport(ReadinessReport.DependencyUnavailable, "bootstrap");
        }
    }
}
