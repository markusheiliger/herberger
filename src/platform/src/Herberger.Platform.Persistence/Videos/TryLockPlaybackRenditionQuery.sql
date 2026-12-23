SELECT pg_try_advisory_xact_lock(hashtextextended('playback-rendition:' || @Key, 0));
