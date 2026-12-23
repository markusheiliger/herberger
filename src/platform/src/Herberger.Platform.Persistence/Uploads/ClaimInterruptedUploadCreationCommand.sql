DELETE FROM app.upload_creation
WHERE target_key = (
    SELECT target_key FROM app.upload_creation
    WHERE cleanup_after <= @Now
    ORDER BY cleanup_after, target_key
    LIMIT 1
    FOR UPDATE SKIP LOCKED
)
RETURNING target_key;
