SELECT t.id, t.name, t.archived_at, t.created_at, t.version,
       coalesce(array_agg(m.id ORDER BY m.id) FILTER (WHERE m.id IS NOT NULL), '{}') AS coach_ids
FROM app.team t
LEFT JOIN app.team_assignment a ON a.team_id = t.id
LEFT JOIN app.member m ON m.id = a.member_id AND m.status <> 'revoked'
WHERE t.id = @Id
GROUP BY t.id;
