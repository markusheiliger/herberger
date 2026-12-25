SELECT true
FROM app.match m
WHERE m.id = @MatchId AND m.archived_at IS NULL
  AND EXISTS (
      SELECT 1 FROM app.team_assignment a WHERE a.team_id = m.team_id AND a.member_id = @MemberId
  )
FOR SHARE OF m;
