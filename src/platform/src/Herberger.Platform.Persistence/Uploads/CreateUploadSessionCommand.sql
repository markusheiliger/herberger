INSERT INTO app.upload_session (id, purpose, owner_member_id, owner_job_attempt_id, match_id, file_name, content_type,
                                target_key, s3_upload_id, declared_size, part_size, part_count, status, created_at, last_activity_at)
SELECT @Id, @Purpose, @OwnerMemberId, @OwnerJobAttemptId, @MatchId, @FileName, @ContentType,
       @TargetKey, @S3UploadId, @DeclaredSize, @PartSize, @PartCount, 'open', @CreatedAt, @CreatedAt
WHERE @OwnerJobAttemptId::uuid IS NULL OR EXISTS (
    SELECT 1 FROM app.job_attempt a
    JOIN app.staff_manager m ON m.id = a.manager_id
    WHERE a.id = @OwnerJobAttemptId AND a.ended_at IS NULL AND m.status = 'active'
      AND COALESCE(a.last_progress_at, a.claimed_at) > @CreatedAt - interval '5 minutes'
    FOR NO KEY UPDATE OF a FOR SHARE OF m
)
ON CONFLICT (owner_job_attempt_id)
WHERE purpose = 'artifact' AND content_type = 'text/plain; charset=utf-8'
DO NOTHING;
