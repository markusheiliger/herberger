DELETE FROM app.access_denial WHERE occurred_at < @OlderThan;
