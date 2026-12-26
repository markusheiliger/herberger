WITH authorized AS (
    SELECT v.id, v.inspection_state
    FROM app.video v
    JOIN app.match m ON m.id = v.match_id
    WHERE v.id = @VideoId AND m.id = @MatchId AND v.deleted_at IS NULL AND m.archived_at IS NULL
      AND EXISTS (SELECT 1 FROM app.team_assignment ta WHERE ta.team_id = m.team_id AND ta.member_id = @RequestedBy)
    FOR SHARE OF v, m
), created AS (
    INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
    SELECT @Id, id, @RequestedBy, 'waiting', @Now, @Now
    FROM authorized
    WHERE inspection_state = 'accepted'
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM created), (SELECT inspection_state FROM authorized);
