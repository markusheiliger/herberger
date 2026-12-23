INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
VALUES (@Id, @VideoId, @RequestedBy, 'waiting', @Now, @Now);
