INSERT INTO app.upload_session (id, purpose, owner_member_id, owner_job_attempt_id, match_id, file_name, content_type,
                                target_key, s3_upload_id, declared_size, part_size, part_count, status, created_at, last_activity_at)
VALUES (@Id, @Purpose, @OwnerMemberId, @OwnerJobAttemptId, @MatchId, @FileName, @ContentType,
        @TargetKey, @S3UploadId, @DeclaredSize, @PartSize, @PartCount, 'open', @CreatedAt, @CreatedAt);
