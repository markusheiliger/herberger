INSERT INTO app.match (id, team_id, title, kickoff_at, notes, created_by, created_at)
SELECT @Id, @TeamId, @Title, @KickoffAt, @Notes, @CreatedBy, @CreatedAt
WHERE EXISTS (
    SELECT 1 FROM app.team_assignment WHERE team_id = @TeamId AND member_id = @CreatedBy
);
