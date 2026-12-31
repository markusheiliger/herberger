UPDATE app.staff_manager
SET status = 'revoked', revoked_by = @RevokedBy, revoked_at = @Now, settlement_status = 'pending'
WHERE id = @Id AND status = 'active';
