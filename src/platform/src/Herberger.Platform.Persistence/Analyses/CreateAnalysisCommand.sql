WITH created AS (
    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
    SELECT @Id, v.id, @RequestedBy, 'waiting', @Now, @Now
    FROM app.video v
    WHERE v.id = @VideoId AND v.inspection_state = 'accepted' AND v.deleted_at IS NULL
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM created);
