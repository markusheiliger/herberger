WITH team AS (
    SELECT id FROM app.team
    WHERE id = @TeamId AND archived_at IS NULL AND (@ExpectedVersion::int IS NULL OR version = @ExpectedVersion)
    FOR UPDATE
),
eligible AS (
    SELECT m.id FROM app.member m
    WHERE m.id = ANY(@MemberIds) AND m.status <> 'revoked' AND EXISTS (SELECT 1 FROM team)
),
check_ok AS (
    SELECT EXISTS (SELECT 1 FROM team)
       AND (SELECT count(*) FROM eligible) = cardinality(@MemberIds::uuid[]) AS ok
),
removed AS (
    DELETE FROM app.team_assignment a
    WHERE a.team_id = @TeamId AND (SELECT ok FROM check_ok) AND NOT (a.member_id = ANY(@MemberIds))
    RETURNING 1
),
added AS (
    INSERT INTO app.team_assignment (team_id, member_id, assigned_at)
    SELECT @TeamId, e.id, @Now FROM eligible e WHERE (SELECT ok FROM check_ok)
    ON CONFLICT DO NOTHING
    RETURNING 1
),
bumped AS (
    UPDATE app.team SET version = version + 1, coach_assignment_version = version + 1
    WHERE id = @TeamId AND (SELECT ok FROM check_ok)
    RETURNING version
)
SELECT EXISTS (SELECT 1 FROM team) AS team_found,
       (SELECT count(*)::int FROM eligible) AS eligible_count,
       (SELECT version FROM bumped) AS version;
