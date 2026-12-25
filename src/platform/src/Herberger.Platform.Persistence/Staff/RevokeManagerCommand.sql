UPDATE app.staff_manager
SET status = 'revoked', revoked_by = @RevokedBy, revoked_at = @Now
WHERE id = @Id AND status = 'active';
