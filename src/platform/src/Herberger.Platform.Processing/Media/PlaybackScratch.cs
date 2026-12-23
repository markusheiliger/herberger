using Herberger.Platform.Persistence.Sql;
using Herberger.Platform.Persistence.Videos;
using Microsoft.Extensions.Configuration;

namespace Herberger.Platform.Processing.Media;

/// <summary>Disk-backed playback output. Keyed files are only reclaimed under the rendition's database lock.</summary>
public sealed class PlaybackScratch(PlatformDatabase database, IConfiguration configuration)
{
    private const string Prefix = "media/";
    private const string Suffix = "/playback.mp4";
    private readonly string _directory = configuration["Herberger:Media:ScratchDirectory"]
        ?? Path.Combine(Path.GetTempPath(), "herberger-media");

    internal static bool IsPlaybackKey(string key) =>
        key.Length == Prefix.Length + 32 + Suffix.Length &&
        key.StartsWith(Prefix, StringComparison.Ordinal) && key.EndsWith(Suffix, StringComparison.Ordinal) &&
        Guid.TryParseExact(key.AsSpan(Prefix.Length, key.Length - Prefix.Length - Suffix.Length), "N", out _);

    internal string CreatePath(string playbackKey)
    {
        Directory.CreateDirectory(_directory);
        return Path.Combine(_directory, $"{VideoName(playbackKey)}-{Guid.NewGuid():N}.mp4");
    }

    // The caller already owns the playback lock.
    internal void DeleteForKey(string playbackKey)
    {
        foreach (var path in Files($"{VideoName(playbackKey)}-*.mp4"))
        {
            if (TryReadVideo(path, out _))
            {
                File.Delete(path);
            }
        }
    }

    internal async Task ReclaimAsync(CancellationToken cancellationToken)
    {
        foreach (var path in Files("*.mp4"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryReadVideo(path, out var videoId))
            {
                var key = $"{Prefix}{videoId:N}{Suffix}";
                await database.WriteAsync(async session =>
                {
                    if (await new TryLockPlaybackRenditionQuery(key).ExecuteAsync(session, cancellationToken).ConfigureAwait(false))
                    {
                        File.Delete(path);
                    }
                }, cancellationToken).ConfigureAwait(false);
            }
            else if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out _))
            {
                // Older versions used unkeyed files. The stamp stops the old Platform before starting the new one.
                File.Delete(path);
            }
        }
    }

    private static string VideoName(string key) => IsPlaybackKey(key)
        ? key[Prefix.Length..^Suffix.Length]
        : throw new ArgumentException("Expected a playback rendition key.", nameof(key));

    private static bool TryReadVideo(string path, out Guid videoId)
    {
        var name = Path.GetFileNameWithoutExtension(path).AsSpan();
        videoId = default;
        return name.Length == 65 && name[32] == '-' && Guid.TryParseExact(name[33..], "N", out _) &&
            Guid.TryParseExact(name[..32], "N", out videoId);
    }

    private IEnumerable<string> Files(string pattern)
    {
        Directory.CreateDirectory(_directory);
        return Directory.EnumerateFiles(_directory, pattern);
    }
}
