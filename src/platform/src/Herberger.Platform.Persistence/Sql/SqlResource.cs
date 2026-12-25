using System.Collections.Concurrent;

namespace Herberger.Platform.Persistence.Sql;

/// <summary>
/// Loads the SQL statement that sits next to a command or query class as an embedded resource
/// (<c>Teams/ListTeamsQuery.sql</c> or, for a named statement, <c>Recovery/WithdrawalWakeups.TakeAsync.sql</c>)
/// and caches it (research R12).
/// </summary>
public static class SqlResource
{
    private static readonly ConcurrentDictionary<(Type Owner, string? Statement), string> _cache = new();

    public static string For<T>(string? statement = null) => For(typeof(T), statement);

    public static string For(Type type, string? statement = null)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _cache.GetOrAdd((type, statement), static key =>
        {
            var name = key.Statement is null ? $"{key.Owner.FullName}.sql" : $"{key.Owner.FullName}.{key.Statement}.sql";
            using var stream = key.Owner.Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The embedded SQL resource '{name}' was not found.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
    }
}
