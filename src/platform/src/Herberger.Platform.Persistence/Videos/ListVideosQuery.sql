SELECT v.id, v.match_id, v.uploaded_by, v.original_file_name, v.source_key, v.playback_key, v.inspection_state, v.rejection_reason, v.container, v.video_codec, v.audio_codec, v.duration_ms, v.width, v.height, v.frame_rate, v.size_bytes, v.created_at, v.deleted_at, v.version, m.title AS match_title, t.name AS team_name
FROM app.video v
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
WHERE v.deleted_at IS NULL
  AND (@MatchId::uuid IS NULL OR v.match_id = @MatchId)
  AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (v.created_at, v.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY v.created_at, v.id
LIMIT @Limit;
