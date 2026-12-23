SELECT id, display_name, contact_email::text AS contact_email, status, registered_by, registered_at, revoked_by, revoked_at, last_seen_at
FROM app.staff_manager
WHERE id = @Id AND status = 'active'
FOR NO KEY UPDATE;
