SELECT true FROM app.team
WHERE id = COALESCE(@TeamId::uuid, (SELECT team_id FROM app.match WHERE id = @MatchId::uuid))
  AND archived_at IS NULL
FOR SHARE;
