SELECT EXISTS (
    SELECT 1
    FROM app.team_assignment a JOIN app.team t ON t.id = a.team_id
    WHERE a.team_id = @TeamId AND a.member_id = @MemberId AND t.archived_at IS NULL
);
