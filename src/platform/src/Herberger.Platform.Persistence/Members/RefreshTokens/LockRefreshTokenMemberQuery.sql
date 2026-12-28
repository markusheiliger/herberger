SELECT m.id
FROM app.member m
JOIN app.member_refresh_token t ON t.member_id = m.id
WHERE t.token_hash = @TokenHash AND m.status = 'active'
FOR NO KEY UPDATE OF m;
