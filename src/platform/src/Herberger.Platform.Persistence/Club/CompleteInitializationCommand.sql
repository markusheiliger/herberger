INSERT INTO app.initialization (singleton, version)
VALUES (true, @Version)
ON CONFLICT (singleton) DO UPDATE SET version = EXCLUDED.version, failed_step = NULL
WHERE app.initialization.version IS NULL OR app.initialization.version < EXCLUDED.version;
