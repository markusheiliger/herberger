WITH eligible AS (
    SELECT v.id
    FROM app.video v
    JOIN app.match m ON m.id = v.match_id
    JOIN app.team t ON t.id = m.team_id
    WHERE v.id = @VideoId AND v.inspection_state = 'accepted' AND v.deleted_at IS NULL
      AND m.archived_at IS NULL AND t.archived_at IS NULL
      AND EXISTS (SELECT 1 FROM app.team_assignment ta WHERE ta.team_id = t.id AND ta.member_id = @RequestedBy)
    FOR SHARE OF v, m, t
), created AS (
    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
    SELECT @Id, id, @RequestedBy, 'waiting', @Now, @Now
    FROM eligible
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM created);
