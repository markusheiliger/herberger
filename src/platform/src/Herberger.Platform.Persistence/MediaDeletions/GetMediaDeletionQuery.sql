SELECT id, status, discovering, total_objects, remaining_objects
FROM app.media_deletion
WHERE id = @Id;
