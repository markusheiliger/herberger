SELECT id FROM app.staff_manager
WHERE settlement_status IN ('pending', 'retrying')
ORDER BY (settlement_status = 'retrying'), revoked_at, id
LIMIT 32;
