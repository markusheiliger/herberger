WITH taken AS (
    SELECT EXISTS (
        SELECT 1 FROM app.team o
        WHERE lower(o.name) = lower(@Name) AND o.archived_at IS NULL AND o.id <> @Id) AS name_taken
),
renamed AS (
    UPDATE app.team
    SET name = @Name, version = version + 1
    WHERE id = @Id AND version = @ExpectedVersion AND archived_at IS NULL AND NOT (SELECT name_taken FROM taken)
    RETURNING version
)
SELECT (SELECT name_taken FROM taken) AS name_taken, (SELECT version FROM renamed) AS version;
