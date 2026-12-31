SELECT id FROM app.staff_manager
WHERE settlement_status IN ('pending', 'retrying') AND id > @AfterId
ORDER BY id
LIMIT 100;
