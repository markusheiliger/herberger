import { execFileSync } from 'node:child_process';

export function seedKeyboardFixtures(): void {
  runFixtureSql(`
    BEGIN;
    DO $$
    DECLARE
        admin_id uuid;
        coach_id uuid;
        team_id uuid := gen_random_uuid();
        match_id uuid := gen_random_uuid();
        video_id uuid := gen_random_uuid();
        analysis_id uuid := gen_random_uuid();
        manager_id uuid := gen_random_uuid();
        job_id uuid := gen_random_uuid();
        attempt_id uuid := gen_random_uuid();
        seeded_at timestamptz := '2026-12-21T09:00:00Z';
    BEGIN
        SELECT id INTO STRICT admin_id FROM app.member WHERE email = 'admin@e2e.example.org';
        SELECT id INTO STRICT coach_id FROM app.member WHERE email = 'coach@e2e.example.org';
        INSERT INTO app.team (id, name, created_at) VALUES (team_id, 'Keyboard fixture team', seeded_at);
        INSERT INTO app.match (id, team_id, title, created_by, created_at)
        VALUES (match_id, team_id, 'Keyboard derby', coach_id, seeded_at);
        INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key, inspection_state,
                               container, video_codec, size_bytes, created_at)
        VALUES (video_id, match_id, coach_id, 'keyboard-derby.mp4', 'keyboard/source', 'keyboard/playback.mp4',
                'accepted', 'mov,mp4', 'h264', 1024, seeded_at);
        INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
        VALUES (analysis_id, video_id, coach_id, 'completed', seeded_at, seeded_at);
        INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
        VALUES (manager_id, 'Keyboard fixture rig', 'rig@e2e.example.org', decode(md5(manager_id::text), 'hex'),
                'active', admin_id, seeded_at);
        INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state,
                             attempt_count, created_at)
        VALUES (job_id, analysis_id, 'render', 1, 1024, false, 'succeeded', 1, seeded_at);
        INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
        VALUES (attempt_id, job_id, 1, manager_id, decode(md5(attempt_id::text), 'hex'), seeded_at, seeded_at, 'succeeded');
        INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
        VALUES (gen_random_uuid(), analysis_id, attempt_id, 'overlay-video', 'keyboard/overlay.mp4', 'video/mp4', 512, seeded_at);
    END;
    $$;
    COMMIT;
  `);
}

// Keep the failed delivery out of other tests, even if the keyboard walkthrough stops early.
export async function withFailedKeyboardDelivery(run: (recipient: string) => Promise<void>): Promise<void> {
  const recipient = 'keyboard-delivery@e2e.example.org';
  runFixtureSql(`
    INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
    VALUES (gen_random_uuid(), 'invitation', '${recipient}',
            '{"clubName":"E2E Club","displayName":"Keyboard Delivery","link":"https://localhost/invitations/unused"}',
            'failed', 3, 'Delivery uncertain', '2026-12-21T09:00:00Z');
  `);
  try {
    await run(recipient);
  } finally {
    runFixtureSql(`
      BEGIN;
      SELECT id FROM app.email_delivery WHERE recipient = '${recipient}' FOR UPDATE;
      DELETE FROM app.email_retry_receipt
      WHERE email_delivery_id IN (SELECT id FROM app.email_delivery WHERE recipient = '${recipient}');
      DELETE FROM app.email_delivery WHERE recipient = '${recipient}';
      COMMIT;
    `);
  }
}

function runFixtureSql(input: string): void {
  const container = process.env.HERBERGER_E2E_POSTGRES_CONTAINER;
  if (container === undefined) {
    // An externally provisioned stamp supplies its own matching fixtures.
    return;
  }
  execFileSync(
    'docker',
    ['exec', '-i', container, 'psql', '-v', 'ON_ERROR_STOP=1', '-U', 'herberger', '-d', 'herberger'],
    { input },
  );
}
