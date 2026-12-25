WITH authorized AS (
    SELECT m.id
    FROM app.match m JOIN app.team t ON t.id = m.team_id
    WHERE m.id = @Id AND t.archived_at IS NULL
      AND EXISTS (SELECT 1 FROM app.team_assignment a WHERE a.team_id = t.id AND a.member_id = @MemberId)
), archived AS (
    UPDATE app.match
    SET archived_at = @Now, version = version + 1
    WHERE id IN (SELECT id FROM authorized) AND archived_at IS NULL
    RETURNING id
)
SELECT EXISTS (SELECT 1 FROM authorized), EXISTS (SELECT 1 FROM archived);
