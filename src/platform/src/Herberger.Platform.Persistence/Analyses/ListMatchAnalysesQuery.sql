SELECT an.id, an.video_id, an.requested_by, an.workflow_instance_id, an.stage, an.stage_changed_at, an.failure_reason, an.created_at,
       v.match_id, m.team_id, m.title AS match_title, t.name AS team_name, v.original_file_name AS video_file_name,
       rq.display_name AS requested_by_name
FROM app.analysis an
JOIN app.video v ON v.id = an.video_id
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
JOIN app.member rq ON rq.id = an.requested_by
WHERE v.match_id = @MatchId AND v.deleted_at IS NULL
  AND m.archived_at IS NULL AND t.archived_at IS NULL
  AND EXISTS (SELECT 1 FROM app.team_assignment ta WHERE ta.team_id = t.id AND ta.member_id = @MemberId)
  AND (@AfterCreatedAt::timestamptz IS NULL OR (an.created_at, an.id) > (@AfterCreatedAt, @AfterId::uuid))
ORDER BY an.created_at, an.id
LIMIT @Limit;
