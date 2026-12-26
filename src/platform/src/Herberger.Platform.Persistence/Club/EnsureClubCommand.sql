SELECT pg_advisory_xact_lock(202612210001);

WITH inserted AS (
    INSERT INTO app.club (id, name, created_at)
    SELECT @Id, @Name, @Now
    WHERE @Name::text IS NOT NULL AND NOT EXISTS (SELECT 1 FROM app.club)
    RETURNING 1
)
SELECT EXISTS (SELECT 1 FROM app.club) OR EXISTS (SELECT 1 FROM inserted);
