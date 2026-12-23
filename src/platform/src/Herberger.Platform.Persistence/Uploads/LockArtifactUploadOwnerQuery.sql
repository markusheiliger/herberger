WITH live_video AS MATERIALIZED (
    SELECT v.id
    FROM app.job_attempt a
    JOIN app.job j ON j.id = a.job_id
    JOIN app.analysis an ON an.id = j.analysis_id
    JOIN app.video v ON v.id = an.video_id
    WHERE a.id = @AttemptId AND v.deleted_at IS NULL
    FOR SHARE OF v
)
SELECT true
FROM live_video
CROSS JOIN app.job_attempt a
WHERE a.id = @AttemptId AND a.ended_at IS NULL
FOR SHARE OF a;
