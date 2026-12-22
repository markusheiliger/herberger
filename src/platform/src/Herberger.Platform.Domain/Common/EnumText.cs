using System.Collections.Concurrent;
using System.Text;

namespace Herberger.Platform.Domain.Common;

/// <summary>
/// Converts enum members to and from the lowercase, hyphenated text stored in the database and used in
/// the contracts, for example <c>DependencyUnavailable</c> and <c>dependency-unavailable</c>.
/// </summary>
public static class EnumText
{
    private static readonly ConcurrentDictionary<Enum, string> _toTextCache = new();

    public static string ToText<T>(T value)
        where T : struct, Enum => _toTextCache.GetOrAdd(value, static v => Hyphenate(v.ToString()));

    public static T Parse<T>(string text)
        where T : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(text);
        foreach (var value in Enum.GetValues<T>())
        {
            if (string.Equals(ToText(value), text, StringComparison.Ordinal))
            {
                return value;
            }
        }

        throw new FormatException($"'{text}' is not a valid {typeof(T).Name}.");
    }

    private static string Hyphenate(string name)
    {
        var builder = new StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c) && i > 0)
            {
                builder.Append('-');
            }

            builder.Append(char.ToLowerInvariant(c));
        }

        return builder.ToString();
    }
}
