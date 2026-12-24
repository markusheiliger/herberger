UPDATE app.analysis an
SET stage = 'withdrawn', stage_changed_at = @Now, failure_reason = NULL
FROM app.video v
JOIN app.match m ON m.id = v.match_id
WHERE an.video_id = v.id
  AND an.stage NOT IN ('completed', 'failed', 'withdrawn')
  AND (@AnalysisId::uuid IS NULL OR an.id = @AnalysisId)
  AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
  AND (@MatchId::uuid IS NULL OR m.id = @MatchId)
  AND (@TeamId::uuid IS NULL OR m.team_id = @TeamId)
RETURNING an.id;
