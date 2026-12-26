SELECT count(*)
FROM (
    SELECT an.id
    FROM app.analysis an
    JOIN app.video v ON v.id = an.video_id
    JOIN app.match m ON m.id = v.match_id
    WHERE an.stage NOT IN ('completed', 'failed', 'withdrawn')
      AND (@AnalysisId::uuid IS NULL OR an.id = @AnalysisId)
      AND (@VideoId::uuid IS NULL OR v.id = @VideoId)
      AND (@MatchId::uuid IS NULL OR m.id = @MatchId)
      AND (@TeamId::uuid IS NULL OR m.team_id = @TeamId)
    ORDER BY an.id
    FOR NO KEY UPDATE OF an
) locked;
