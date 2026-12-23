SELECT true
FROM app.video v
JOIN app.match m ON m.id = v.match_id
JOIN app.team t ON t.id = m.team_id
WHERE v.id = @VideoId AND v.inspection_state = 'accepted' AND v.deleted_at IS NULL
  AND m.archived_at IS NULL AND t.archived_at IS NULL
FOR SHARE OF v, m, t;
