UPDATE app.video
SET inspection_state = @State,
    rejection_reason = @RejectionReason,
    playback_key = @PlaybackKey,
    container = @Container,
    video_codec = @VideoCodec,
    audio_codec = @AudioCodec,
    duration_ms = @DurationMs,
    width = @Width,
    height = @Height,
    frame_rate = @FrameRate,
    size_bytes = COALESCE(@SizeBytes, size_bytes),
    version = version + 1
WHERE id = @Id AND inspection_state = 'pending' AND deleted_at IS NULL;
