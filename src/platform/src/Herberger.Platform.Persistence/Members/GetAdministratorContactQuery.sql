SELECT display_name
FROM app.member
WHERE is_administrator AND status = 'active'
ORDER BY activated_at NULLS LAST, id
LIMIT 1;
