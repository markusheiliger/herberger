DELETE FROM app.job_failure_recipient WHERE job_id = @JobId AND member_id <= @AfterMemberId;
UPDATE app.job_failure_notification SET after_member_id = @AfterMemberId WHERE job_id = @JobId
