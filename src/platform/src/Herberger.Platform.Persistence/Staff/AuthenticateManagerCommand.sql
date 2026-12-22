UPDATE app.staff_manager
SET last_seen_at = @Now
WHERE secret_hash = @SecretHash AND status = 'active'
RETURNING id, display_name, contact_email::text AS contact_email, status, registered_by, registered_at, revoked_by, revoked_at, last_seen_at;
