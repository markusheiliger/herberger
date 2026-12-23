SELECT v.deleted_at IS NOT NULL
FROM app.analysis an
JOIN app.video v ON v.id = an.video_id
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
WHERE an.id = @AnalysisId
FOR SHARE OF v, m, t;
