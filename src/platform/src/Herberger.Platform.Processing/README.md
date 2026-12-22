# Herberger.Platform.Processing

Durable processing state and media preparation on the Platform.

**Belongs here**: the embedded Workflow Core workflows (media intake and analysis), job
claiming, claim expiry and retries, startup recovery, and supervision of `ffprobe` and FFmpeg
for media inspection and preparation.

**Does not belong here**: detection or rendering (Staff Containers do that), camera
normalization (the Client does that), HTTP endpoints (Api) or SQL (Persistence).

Back to [Platform projects](../README.md).
