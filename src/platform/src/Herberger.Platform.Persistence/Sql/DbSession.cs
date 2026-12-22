using Npgsql;

namespace Herberger.Platform.Persistence.Sql;

/// <summary>An open connection, and the transaction when one is active, passed to commands and queries.</summary>
public sealed class DbSession(NpgsqlConnection connection, NpgsqlTransaction? transaction)
{
    public NpgsqlConnection Connection { get; } = connection;

    public NpgsqlTransaction? Transaction { get; } = transaction;
}
