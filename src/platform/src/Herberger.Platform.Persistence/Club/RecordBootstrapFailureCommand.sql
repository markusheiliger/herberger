INSERT INTO app.initialization (singleton, version, failed_step) VALUES (true, NULL, @Step)
ON CONFLICT (singleton) DO UPDATE SET failed_step = EXCLUDED.failed_step
WHERE app.initialization.version IS NULL OR app.initialization.version < @TargetVersion
