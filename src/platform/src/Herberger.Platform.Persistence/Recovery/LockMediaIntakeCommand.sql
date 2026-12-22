SELECT pg_advisory_xact_lock(hashtextextended('media-intake:' || @VideoId::text, 0));
