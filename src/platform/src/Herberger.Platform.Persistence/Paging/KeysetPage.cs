using System.Buffers.Text;
using System.Globalization;
using System.Text;

namespace Herberger.Platform.Persistence.Paging;

/// <summary>A position in a list ordered by <c>(created_at, id)</c>.</summary>
public readonly record struct KeysetCursor(DateTimeOffset CreatedAt, Guid Id);

/// <summary>A page request: the page size and, for later pages, the position to continue after.</summary>
public sealed record PageRequest(int Limit, KeysetCursor? After)
{
    public const int DefaultLimit = 50;
    public const int MaximumLimit = 100;

    /// <summary>Fetches one extra row so the page knows whether a next page exists.</summary>
    public int FetchCount => Limit + 1;

    public DateTimeOffset? AfterCreatedAt => After?.CreatedAt;

    public Guid? AfterId => After?.Id;
}

/// <summary>One page of results and the opaque cursor for the next page, or null on the last page (FR-021).</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>Keyset pagination over <c>(created_at, id)</c> with opaque cursors (research R12).</summary>
public static class KeysetPage
{
    /// <summary>Applies the default of 50 and the maximum of 100; returns null for an invalid limit or cursor.</summary>
    public static PageRequest? TryCreateRequest(int? limit, string? cursor)
    {
        var size = limit ?? PageRequest.DefaultLimit;
        if (size < 1)
        {
            return null;
        }

        size = Math.Min(size, PageRequest.MaximumLimit);
        if (string.IsNullOrEmpty(cursor))
        {
            return new PageRequest(size, null);
        }

        return TryDecode(cursor, out var after) ? new PageRequest(size, after) : null;
    }

    public static Page<T> Create<T>(IReadOnlyList<T> rows, PageRequest request, Func<T, KeysetCursor> keyOf)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(keyOf);
        if (rows.Count <= request.Limit)
        {
            return new Page<T>(rows, null);
        }

        var items = rows.Take(request.Limit).ToArray();
        return new Page<T>(items, Encode(keyOf(items[^1])));
    }

    public static string Encode(KeysetCursor cursor)
    {
        var text = string.Create(CultureInfo.InvariantCulture, $"{cursor.CreatedAt.UtcTicks}:{cursor.Id:N}");
        return Base64Url.EncodeToString(Encoding.UTF8.GetBytes(text));
    }

    public static bool TryDecode(string cursor, out KeysetCursor value)
    {
        value = default;
        try
        {
            var text = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(cursor));
            var parts = text.Split(':');
            if (parts.Length != 2
                || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                || ticks > DateTimeOffset.MaxValue.UtcTicks
                || !Guid.TryParseExact(parts[1], "N", out var id))
            {
                return false;
            }

            value = new KeysetCursor(new DateTimeOffset(ticks, TimeSpan.Zero), id);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
