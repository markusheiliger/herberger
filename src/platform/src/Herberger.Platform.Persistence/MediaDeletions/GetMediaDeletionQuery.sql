SELECT id, status, discovering, total_objects, remaining_objects
FROM app.media_deletion
WHERE id = @Id OR video_id = @VideoId OR artifact_id = @ArtifactId;
