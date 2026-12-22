SELECT ar.id, ar.analysis_id, ar.job_attempt_id, ar.kind, ar.object_key, ar.content_type, ar.size_bytes, ar.created_at, ar.deleted_at, ar.version
FROM app.artifact ar
JOIN app.analysis an ON an.id = ar.analysis_id
JOIN app.video v ON v.id = an.video_id
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
WHERE ar.id = @Id AND ar.deleted_at IS NULL
  AND (@MemberId::uuid IS NULL OR (
        v.deleted_at IS NULL AND m.archived_at IS NULL AND t.archived_at IS NULL
        AND EXISTS (SELECT 1 FROM app.team_assignment ta WHERE ta.team_id = t.id AND ta.member_id = @MemberId)));
