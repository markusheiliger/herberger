SELECT t.id, t.name, t.archived_at, t.created_at, t.version,
       coalesce(array_agg(a.member_id ORDER BY a.member_id) FILTER (WHERE m.status <> 'revoked'), '{}') AS coach_ids
FROM app.team t
LEFT JOIN app.team_assignment a ON a.team_id = t.id
LEFT JOIN app.member m ON m.id = a.member_id
WHERE t.id = @Id
GROUP BY t.id;
