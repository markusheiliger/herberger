INSERT INTO app.initialization (singleton, completed_version, completed_at)
VALUES (true, @Version, @Now)
ON CONFLICT (singleton) DO UPDATE
    SET completed_version = EXCLUDED.completed_version, completed_at = EXCLUDED.completed_at
    WHERE app.initialization.completed_version <> EXCLUDED.completed_version;
