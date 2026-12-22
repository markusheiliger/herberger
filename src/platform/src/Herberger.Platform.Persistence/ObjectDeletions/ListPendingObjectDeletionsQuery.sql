SELECT object_key
FROM app.object_deletion
WHERE @AfterKey::text IS NULL OR object_key > @AfterKey
ORDER BY object_key
LIMIT @Limit;
