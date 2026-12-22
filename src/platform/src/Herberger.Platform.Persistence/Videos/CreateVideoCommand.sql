INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, inspection_state, size_bytes, created_at)
VALUES (@Id, @MatchId, @UploadedBy, @OriginalFileName, @SourceKey, 'pending', @SizeBytes, @CreatedAt);
