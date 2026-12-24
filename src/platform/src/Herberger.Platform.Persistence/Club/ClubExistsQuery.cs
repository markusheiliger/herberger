using Dapper;
using Herberger.Platform.Persistence.Sql;

namespace Herberger.Platform.Persistence.Club;

/// <summary>Checks whether the first-initialization transaction committed its club row.</summary>
public static class ClubExistsQuery
{
    public static Task<bool> ExecuteAsync(PlatformDatabase database, CancellationToken cancellationToken) =>
        database.ReadAsync(session => session.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            SqlResource.For(typeof(ClubExistsQuery)), cancellationToken: cancellationToken)), cancellationToken);
}
