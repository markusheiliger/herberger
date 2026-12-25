INSERT INTO app.initialization (singleton, version)
VALUES (true, @Version)
ON CONFLICT (singleton) DO UPDATE SET version = EXCLUDED.version
WHERE app.initialization.version < EXCLUDED.version;
