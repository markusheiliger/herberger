UPDATE app.member
SET notification_emails_enabled = @Enabled,
    version = version + 1
WHERE id = @Id
RETURNING version;
