WITH authorized AS (
    SELECT m.id FROM app.match m
    JOIN app.team_assignment a ON a.team_id = m.team_id
    WHERE m.id = @Id AND a.member_id = @MemberId
), changed AS (
    UPDATE app.match
    SET title = @Title, kickoff_at = @KickoffAt, notes = @Notes, version = version + 1
    WHERE id IN (SELECT id FROM authorized) AND version = @ExpectedVersion AND archived_at IS NULL
    RETURNING version
)
SELECT EXISTS (SELECT 1 FROM authorized), (SELECT version FROM changed);
