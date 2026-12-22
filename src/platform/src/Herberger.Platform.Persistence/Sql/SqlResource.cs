using System.Collections.Concurrent;

namespace Herberger.Platform.Persistence.Sql;

/// <summary>
/// Loads the SQL statement that sits next to a command or query class as an embedded resource
/// (<c>Teams/ListTeamsQuery.cs</c> uses <c>Teams/ListTeamsQuery.sql</c>) and caches it (research R12).
/// </summary>
public static class SqlResource
{
    private static readonly ConcurrentDictionary<Type, string> _cache = new();

    public static string For<T>() => For(typeof(T));

    public static string For(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _cache.GetOrAdd(type, static t =>
        {
            var name = $"{t.FullName}.sql";
            using var stream = t.Assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"The embedded SQL resource '{name}' was not found.");
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        });
    }
}
