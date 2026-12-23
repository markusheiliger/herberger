namespace Herberger.Platform.Domain.Media;

/// <summary>
/// The operator-configurable media limits and accepted formats (research R10). Defaults: H.264 video with AAC or
/// no audio, in MP4, MOV or MKV, up to 20 GiB, 4 hours and 3840×2160.
/// </summary>
public sealed class MediaLimits
{
    /// <summary>The hard limit for simultaneous FFmpeg and ffprobe processes combined.</summary>
    public const int ProcessConcurrencyCeiling = 2;

    public long MaxSizeBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    public int MaxDurationSeconds { get; set; } = 4 * 60 * 60;

    public int MaxWidth { get; set; } = 3840;

    public int MaxHeight { get; set; } = 2160;

    /// <summary>ffprobe format names: <c>mov</c> and <c>mp4</c> cover MP4 and MOV, <c>matroska</c> covers MKV.</summary>
    public IList<string> AcceptedContainers { get; } = ["mov", "mp4", "matroska"];

    public IList<string> AcceptedVideoCodecs { get; } = ["h264"];

    /// <summary>Audio codecs accepted when a video has sound; videos without sound are always accepted.</summary>
    public IList<string> AcceptedAudioCodecs { get; } = ["aac"];

    /// <summary>The requested process limit, bounded to 1 through <see cref="ProcessConcurrencyCeiling"/>.</summary>
    public int MaxConcurrentProcesses { get; set; } = ProcessConcurrencyCeiling;

    public int ProcessTimeoutSeconds { get; set; } = 30 * 60;
}
