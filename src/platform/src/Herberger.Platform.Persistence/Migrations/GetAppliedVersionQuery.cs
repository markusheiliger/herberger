using Dapper;
using Herberger.Platform.Persistence.Sql;
using Npgsql;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Reads the newest applied migration, or null for an absent version table and 0 for an empty one.</summary>
public static class GetAppliedVersionQuery
{
    public static async Task<long?> ExecuteAsync(NpgsqlDataSource dataSource, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        await using var connection = await dataSource.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        return await VersionTableExistsQuery.ExecuteAsync(connection, cancellationToken).ConfigureAwait(false)
            ? await connection.ExecuteScalarAsync<long>(new CommandDefinition(
                SqlResource.For(typeof(GetAppliedVersionQuery)), cancellationToken: cancellationToken)).ConfigureAwait(false)
            : null;
    }
}
