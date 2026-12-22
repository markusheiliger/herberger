INSERT INTO app.member (id, email, display_name, is_administrator, status, security_stamp, invited_by, invited_at)
VALUES (@Id, @Email, @DisplayName, @IsAdministrator, @Status, @SecurityStamp, @InvitedBy, @InvitedAt)
ON CONFLICT (email) DO NOTHING
RETURNING id;
