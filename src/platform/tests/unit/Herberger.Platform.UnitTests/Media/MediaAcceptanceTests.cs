using Herberger.Platform.Domain.Media;
using Herberger.Platform.Processing.Media;

namespace Herberger.Platform.UnitTests.Media;

/// <summary>Which inspected media is accepted, and how ffprobe output becomes recorded properties (research R10; FR-024, FR-025).</summary>
public sealed class MediaAcceptanceTests
{
    private static readonly MediaLimits _limits = new();

    [Theory]
    [InlineData("mp4", "h264", "aac")]
    [InlineData("mov", "h264", "aac")]
    [InlineData("matroska", "h264", null)]
    public void H264_with_aac_or_no_audio_in_mp4_mov_or_mkv_is_accepted(string container, string videoCodec, string? audioCodec) =>
        Assert.Null(MediaAcceptance.Evaluate(new MediaProperties(container, videoCodec, audioCodec, 60_000, 1920, 1080, 25), _limits));

    [Theory]
    [InlineData("avi", "h264", null, 1920, 1080, 60, "Unsupported file format")]
    [InlineData("mov,mp4,m4a,3gp,3g2,mj2", "h264", null, 1920, 1080, 60, "Unsupported file format")]
    [InlineData("matroska,webm", "h264", null, 1920, 1080, 60, "Unsupported file format")]
    [InlineData("matroska", null, "aac", null, null, 60, "no video track")]
    [InlineData("matroska", "vp9", null, 1920, 1080, 60, "Unsupported codec")]
    [InlineData("matroska", "h264", "opus", 1920, 1080, 60, "Unsupported audio codec")]
    [InlineData("matroska", "h264", null, 7680, 4320, 60, "3840×2160")]
    [InlineData("matroska", "h264", null, 1920, 1080, 4 * 3600 + 1, "longer than 4 hours")]
    public void Unsupported_media_is_rejected_with_a_reason_and_next_step(
        string container, string? videoCodec, string? audioCodec, int? width, int? height, int seconds, string expected)
    {
        var reason = MediaAcceptance.Evaluate(new MediaProperties(container, videoCodec, audioCodec, seconds * 1000L, width, height, 25), _limits);

        Assert.NotNull(reason);
        Assert.Contains(expected, reason, StringComparison.Ordinal);
        Assert.EndsWith(".", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_short_duration_limit_is_inclusive_and_reported_exactly()
    {
        var limits = new MediaLimits { MaxDurationSeconds = 90 };
        var properties = new MediaProperties("mp4", "h264", null, 90_000, 1920, 1080, 25);

        Assert.Null(MediaAcceptance.Evaluate(properties, limits));
        var reason = MediaAcceptance.Evaluate(properties with { DurationMs = 90_001 }, limits);
        Assert.Contains("longer than 90 seconds", reason, StringComparison.Ordinal);
        Assert.Contains("Split it into shorter parts and upload them separately.", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_verifiable_stream_duration_is_used_when_the_container_duration_is_invalid()
    {
        const string json = """
            {
              "streams": [{ "codec_type": "video", "codec_name": "h264", "duration": "12.500", "width": 320, "height": 240 }],
              "format": { "format_name": "mp4", "duration": "Infinity" }
            }
            """;

        var properties = MediaInspector.Parse(json);

        Assert.NotNull(properties);
        Assert.Equal(12_500, properties.DurationMs);
        Assert.Null(MediaAcceptance.Evaluate(properties, _limits));
    }

    [Theory]
    [InlineData(null, 1920, 1080)]
    [InlineData(0L, 1920, 1080)]
    [InlineData(-1L, 1920, 1080)]
    [InlineData(60_000L, null, 1080)]
    [InlineData(60_000L, 0, 1080)]
    [InlineData(60_000L, -1, 1080)]
    [InlineData(60_000L, 1920, null)]
    [InlineData(60_000L, 1920, 0)]
    [InlineData(60_000L, 1920, -1)]
    public void Unverifiable_duration_or_dimensions_are_rejected(long? durationMs, int? width, int? height)
    {
        var reason = MediaAcceptance.Evaluate(new MediaProperties("mp4", "h264", null, durationMs, width, height, 25), _limits);

        Assert.Equal(MediaAcceptance.UnverifiedPropertiesReason, reason);
    }

    [Fact]
    public void Ffprobe_output_becomes_recorded_properties()
    {
        const string json = """
            {
              "streams": [
                { "codec_type": "video", "codec_name": "mjpeg", "disposition": { "attached_pic": 1 } },
                { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, "avg_frame_rate": "30000/1001" },
                { "codec_type": "audio", "codec_name": "aac" }
              ],
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "5400.250000", "tags": { "major_brand": "isom" } }
            }
            """;

        var properties = MediaInspector.Parse(json);

        Assert.Equal(new MediaProperties("mp4", "h264", "aac", 5_400_250, 1920, 1080, 29.97), properties);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("""{ "streams": [] }""")]
    public void Unreadable_ffprobe_output_means_not_media(string json) => Assert.Null(MediaInspector.Parse(json));
}
