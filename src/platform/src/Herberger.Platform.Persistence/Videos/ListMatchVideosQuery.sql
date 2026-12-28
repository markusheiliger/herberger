SELECT v.id, v.match_id, v.uploaded_by, v.original_file_name, v.source_key, v.playback_key, v.inspection_state, v.rejection_reason, v.container, v.video_codec, v.audio_codec, v.duration_ms, v.width, v.height, v.frame_rate, v.size_bytes, v.created_at, v.deleted_at, v.version
FROM app.video v
WHERE v.match_id = @MatchId AND v.deleted_at IS NULL
  AND EXISTS (SELECT 1 FROM app.match m JOIN app.team t ON t.id = m.team_id
              JOIN app.team_assignment a ON a.team_id = t.id
              WHERE m.id = v.match_id AND m.archived_at IS NULL AND t.archived_at IS NULL AND a.member_id = @MemberId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (v.created_at, v.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY v.created_at, v.id
LIMIT @Limit;
