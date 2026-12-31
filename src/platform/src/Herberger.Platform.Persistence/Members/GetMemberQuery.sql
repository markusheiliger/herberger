SELECT id, email::text AS email, display_name, is_administrator, status, invited_at, activated_at, revoked_at, version
FROM app.member
WHERE id = @Id;
