INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
VALUES (@Id, @DisplayName, @ContactEmail, @SecretHash, 'active', @RegisteredBy, @Now)
ON CONFLICT (id) DO NOTHING;
