INSERT INTO app.access_denial (id, occurred_at, caller_kind, caller_id, operation, reason)
VALUES (@Id, @OccurredAt, @CallerKind, @CallerId, @Operation, @Reason)
ON CONFLICT (id) DO NOTHING;
