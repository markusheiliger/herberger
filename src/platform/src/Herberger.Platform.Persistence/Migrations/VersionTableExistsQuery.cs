using Dapper;
using Herberger.Platform.Persistence.Sql;
using Npgsql;

namespace Herberger.Platform.Persistence.Migrations;

internal static class VersionTableExistsQuery
{
    // PostgreSQL resolves table names before execution, so the existence check must be a separate statement.
    public static Task<bool> ExecuteAsync(NpgsqlConnection connection, CancellationToken cancellationToken) =>
        connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(VersionTableExistsQuery)), cancellationToken: cancellationToken));
}
