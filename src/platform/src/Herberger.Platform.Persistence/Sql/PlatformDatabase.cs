using System.Data;
using Npgsql;

namespace Herberger.Platform.Persistence.Sql;

/// <summary>Opens sessions on the club database. Writes that belong together share one transaction (research R12).</summary>
public sealed class PlatformDatabase
{
    public PlatformDatabase(NpgsqlDataSource dataSource)
    {
        DapperConfiguration.EnsureConfigured();
        DataSource = dataSource;
    }

    public NpgsqlDataSource DataSource { get; }

    public async Task<T> ReadAsync<T>(Func<DbSession, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await work(new DbSession(connection, null)).ConfigureAwait(false);
    }

    public async Task<T> WriteAsync<T>(
        Func<DbSession, Task<T>> work,
        CancellationToken cancellationToken,
        IsolationLevel isolationLevel = IsolationLevel.ReadCommitted)
    {
        ArgumentNullException.ThrowIfNull(work);
        await using var connection = await DataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(isolationLevel, cancellationToken).ConfigureAwait(false);
        var result = await work(new DbSession(connection, transaction)).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result;
    }

    public Task WriteAsync(Func<DbSession, Task> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        return WriteAsync<bool>(
            async session =>
            {
                await work(session).ConfigureAwait(false);
                return true;
            },
            cancellationToken);
    }
}
