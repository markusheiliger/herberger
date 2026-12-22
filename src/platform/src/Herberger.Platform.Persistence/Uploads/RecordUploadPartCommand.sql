WITH touched AS (
    UPDATE app.upload_session
    SET last_activity_at = @Now
    WHERE id = @SessionId AND status = 'open'
    RETURNING id
),
stored AS (
    INSERT INTO app.upload_part (upload_session_id, part_number, etag, size_bytes, received_at)
    SELECT id, @PartNumber, @Etag, @SizeBytes, @Now FROM touched
    ON CONFLICT (upload_session_id, part_number)
    DO UPDATE SET etag = excluded.etag, size_bytes = excluded.size_bytes, received_at = excluded.received_at
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM stored);
