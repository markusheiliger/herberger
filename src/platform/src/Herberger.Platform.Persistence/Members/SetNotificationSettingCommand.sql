WITH active_member AS (
    SELECT id, is_administrator
    FROM app.member
    WHERE id = @Id AND status = 'active' AND security_stamp = @SecurityStamp
    FOR NO KEY UPDATE
),
updated AS (
    UPDATE app.member m
    SET notification_emails_enabled = @Enabled,
        version = m.version + 1
    FROM active_member a
    WHERE m.id = a.id AND (NOT @RequireAdministrator OR a.is_administrator)
    RETURNING m.id
)
SELECT CASE
    WHEN EXISTS (SELECT 1 FROM updated) THEN 'updated'
    WHEN EXISTS (SELECT 1 FROM active_member) THEN 'forbidden'
    ELSE 'revoked'
END;
