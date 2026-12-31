WITH finished AS (
    UPDATE app.media_deletion
    SET status = 'completed', completed_at = @Now
    WHERE id = @Id AND status = 'pending' AND NOT discovering AND remaining_objects = 0
    RETURNING video_id
), attempts AS (
    UPDATE app.job_attempt ja
    SET log_object_key = NULL, log_size_bytes = NULL
    FROM app.job j, app.analysis an, finished d
    WHERE ja.job_id = j.id AND j.analysis_id = an.id AND an.video_id = d.video_id
    RETURNING ja.id
), events AS (
    DELETE FROM app.job_attempt_event WHERE attempt_id IN (SELECT id FROM attempts)
)
DELETE FROM app.job_attempt_rejection WHERE attempt_id IN (SELECT id FROM attempts);
