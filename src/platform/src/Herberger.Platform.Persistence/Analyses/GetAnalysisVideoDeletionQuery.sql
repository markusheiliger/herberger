SELECT v.deleted_at IS NOT NULL
FROM app.analysis an
JOIN app.video v ON v.id = an.video_id
WHERE an.id = @AnalysisId
FOR SHARE OF v;
