using System.Net.Sockets;
using Npgsql;

namespace Herberger.Platform.Api.Problems;

internal static class PostgresOutage
{
    internal static string? Describe(Exception exception) => exception switch
    {
        PostgresException
        {
            SqlState: PostgresErrorCodes.ConnectionException or PostgresErrorCodes.SqlClientUnableToEstablishSqlConnection
            or PostgresErrorCodes.ConnectionDoesNotExist or PostgresErrorCodes.SqlServerRejectedEstablishmentOfSqlConnection
            or PostgresErrorCodes.ConnectionFailure or PostgresErrorCodes.AdminShutdown
            or PostgresErrorCodes.CrashShutdown or PostgresErrorCodes.CannotConnectNow or PostgresErrorCodes.TooManyConnections
        } postgres => $"SQLSTATE {postgres.SqlState}",
        PostgresException => null,
        TimeoutException or NpgsqlException { InnerException: TimeoutException } => "timed out",
        SocketException socket => $"socket error {socket.SocketErrorCode}",
        NpgsqlException { InnerException: SocketException socket } => $"socket error {socket.SocketErrorCode}",
        NpgsqlException { InnerException: IOException } => "transport error",
        _ => null,
    };
}
