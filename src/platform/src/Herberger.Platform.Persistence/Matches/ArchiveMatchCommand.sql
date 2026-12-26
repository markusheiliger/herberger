WITH authorized AS (
    SELECT m.id
    FROM app.match m
    JOIN app.team_assignment a ON a.team_id = m.team_id
    WHERE m.id = @Id AND a.member_id = @MemberId
), archived AS (
    UPDATE app.match
    SET archived_at = @Now, version = version + 1
    WHERE id IN (SELECT id FROM authorized) AND archived_at IS NULL
    RETURNING id
)
SELECT EXISTS (SELECT 1 FROM authorized), EXISTS (SELECT 1 FROM archived);
