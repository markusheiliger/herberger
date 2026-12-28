import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { existsSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { GenericContainer, ImageName, Wait, type StartedTestContainer } from 'testcontainers';
import {
  accountTimingLinksVariable,
  administrator,
  baseURL,
  coach,
  e2ePort,
  failedAnalysisLinkVariable,
  timingSamples,
  type AccountTimingLinks,
} from './environment';
import { SmtpCapture } from './smtp-capture';

const here = path.dirname(fileURLToPath(import.meta.url));
const apiDirectory = path.resolve(here, '../../Herberger.Platform.Api');

export interface E2eState {
  postgres: StartedTestContainer;
  rustfs: StartedTestContainer;
  smtp: SmtpCapture;
  platform: ChildProcess;
  secrets: string;
}

declare global {
  var herbergerE2e: E2eState | undefined;
}

/**
 * Runs the Platform as a stamp does (T053): PostgreSQL and RustFS in containers, runtime secrets in files, the
 * one-shot `initialize` step, then the Platform serving the built Management Web UI over HTTPS. The first
 * administrator and a coach are seeded through their real invitation emails, captured by a local SMTP server.
 * Set HERBERGER_E2E_BASE_URL to test an already running stamp instead.
 */
export default async function globalSetup(): Promise<void> {
  if (process.env.HERBERGER_E2E_BASE_URL !== undefined) {
    return;
  }
  // The seeding requests below trust the Platform's self-signed certificate.
  process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';

  const apiDll = findApiDll();
  if (!existsSync(path.join(apiDirectory, 'wwwroot', 'index.html'))) {
    throw new Error('The Management Web UI is not built. Run `npm run build` first.');
  }

  const [postgres, rustfs, smtp] = await Promise.all([
    serviceContainer('postgres@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325')
      .withEnvironment({ POSTGRES_USER: 'herberger', POSTGRES_PASSWORD: 'e2e-postgres', POSTGRES_DB: 'herberger' })
      .withExposedPorts(5432)
      .withWaitStrategy(Wait.forLogMessage(/database system is ready to accept connections/, 2))
      .start(),
    serviceContainer('rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620')
      .withEnvironment({
        RUSTFS_ACCESS_KEY: 'e2e-access',
        RUSTFS_SECRET_KEY: 'e2e-secret-key',
        RUSTFS_VOLUMES: '/data',
      })
      .withExposedPorts(9000)
      .withWaitStrategy(Wait.forHttp('/health', 9000))
      .start(),
    SmtpCapture.start(),
  ]);

  const secrets = mkdtempSync(path.join(tmpdir(), 'herberger-e2e-'));
  const certificatePassword = 'e2e-certificate';
  const certificate = path.join(secrets, 'tls_certificate');
  const exported = spawnSync('dotnet', ['dev-certs', 'https', '-ep', certificate, '-p', certificatePassword], {
    encoding: 'utf8',
  });
  if (exported.status !== 0) {
    throw new Error(`Exporting a development certificate failed: ${exported.stdout}${exported.stderr}`);
  }
  for (const [name, value] of Object.entries({
    postgres_password: 'e2e-postgres',
    s3_access_key: 'e2e-access',
    s3_secret_key: 'e2e-secret-key',
    smtp_password: '',
    tls_certificate_password: certificatePassword,
  })) {
    writeFileSync(path.join(secrets, name), value, { mode: 0o600 });
  }

  const env: NodeJS.ProcessEnv = {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Production',
    HERBERGER_SECRETS_DIR: secrets,
    Herberger__Https__Port: String(e2ePort),
    Herberger__PublicBaseUrl: new URL('/', baseURL).href,
    Herberger__Club__Name: 'E2E Club',
    Herberger__Club__FirstAdministratorEmail: administrator.email,
    Herberger__Database__Host: postgres.getHost(),
    Herberger__Database__Port: String(postgres.getMappedPort(5432)),
    Herberger__Database__Name: 'herberger',
    Herberger__Database__UserName: 'herberger',
    Herberger__ObjectStore__Endpoint: `http://${rustfs.getHost()}:${rustfs.getMappedPort(9000)}`,
    Herberger__ObjectStore__Bucket: 'herberger-media',
    Herberger__Smtp__Host: '127.0.0.1',
    Herberger__Smtp__Port: String(smtp.port),
    Herberger__Smtp__UseStartTls: 'false',
    Herberger__Smtp__From: 'platform@e2e.example.org',
    Herberger__Smtp__PollInterval: '00:00:01',
  };

  const initialized = spawnSync('dotnet', [apiDll, 'initialize'], { cwd: apiDirectory, env, encoding: 'utf8' });
  if (initialized.status !== 0) {
    throw new Error(`initialize failed (exit ${initialized.status}):\n${initialized.stdout}\n${initialized.stderr}`);
  }

  const platform = spawn('dotnet', [apiDll], { cwd: apiDirectory, env, stdio: ['ignore', 'pipe', 'pipe'] });
  let output = '';
  platform.stdout.on('data', (chunk: Buffer) => (output += chunk.toString()));
  platform.stderr.on('data', (chunk: Buffer) => (output += chunk.toString()));
  globalThis.herbergerE2e = { postgres, rustfs, smtp, platform, secrets };

  await waitUntilReady(platform, () => output);
  await seed(smtp);
  await seedTimingFixtures(postgres);
  process.env[accountTimingLinksVariable] = JSON.stringify(await seedAccountTimingLinks(smtp));
  process.env[failedAnalysisLinkVariable] = await smtp.waitForUrl(administrator.email, '/analyses');
}

function serviceContainer(reference: string): GenericContainer {
  const resolved = ImageName.fromString(reference).toString();
  if (!/^[^@\s]+@sha256:[0-9a-f]{64}$/.test(resolved)) {
    throw new Error(`The Playwright service image must be pinned by digest: ${resolved}`);
  }
  return new GenericContainer(reference);
}

function findApiDll(): string {
  for (const configuration of ['Release', 'Debug']) {
    const candidate = path.join(apiDirectory, 'bin', configuration, 'net10.0', 'Herberger.Platform.Api.dll');
    if (existsSync(candidate)) {
      return candidate;
    }
  }
  throw new Error('The Platform is not built. Run `dotnet build` in src/platform first.');
}

async function waitUntilReady(platform: ChildProcess, output: () => string): Promise<void> {
  const deadline = Date.now() + 90_000;
  while (Date.now() < deadline) {
    if (platform.exitCode !== null) {
      throw new Error(`The Platform exited with ${platform.exitCode}:\n${output()}`);
    }
    try {
      if ((await fetch(`${baseURL}/health/ready`)).ok) {
        return;
      }
    } catch {
      // Not listening yet.
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  throw new Error(`The Platform did not become ready:\n${output()}`);
}

/** A cookie-keeping client for the Management API, used only for seeding. */
class Session {
  private readonly cookies = new Map<string, string>();

  async request(method: string, apiPath: string, body?: unknown): Promise<Response> {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (body !== undefined) {
      headers['Content-Type'] = 'application/json';
    }
    if (this.cookies.size > 0) {
      headers.Cookie = [...this.cookies].map(([name, value]) => `${name}=${value}`).join('; ');
    }
    const xsrf = this.cookies.get('XSRF-TOKEN');
    if (method !== 'GET' && xsrf !== undefined) {
      headers['X-XSRF-TOKEN'] = decodeURIComponent(xsrf);
    }
    const response = await fetch(`${baseURL}/api/management/v1${apiPath}`, {
      method,
      headers,
      body: body === undefined ? null : JSON.stringify(body),
    });
    for (const cookie of response.headers.getSetCookie()) {
      const [pair = ''] = cookie.split(';');
      const index = pair.indexOf('=');
      this.cookies.set(pair.slice(0, index), pair.slice(index + 1));
    }
    if (!response.ok) {
      throw new Error(`${method} ${apiPath} failed with ${response.status}: ${await response.text()}`);
    }
    return response;
  }
}

async function seed(smtp: SmtpCapture): Promise<void> {
  const anonymous = new Session();
  const adminToken = await smtp.waitForLink(administrator.email, '/invitations');
  await anonymous.request('POST', `/auth/invitations/${encodeURIComponent(adminToken)}/activate`, {
    password: administrator.password,
  });

  const admin = new Session();
  await admin.request('POST', '/auth/sign-in', administrator);
  await admin.request('GET', '/me');
  await admin.request('POST', '/members/invitations', {
    email: coach.email,
    displayName: coach.displayName,
    isAdministrator: false,
  });

  const coachToken = await smtp.waitForLink(coach.email, '/invitations');
  await anonymous.request('POST', `/auth/invitations/${encodeURIComponent(coachToken)}/activate`, {
    password: coach.password,
  });
}

async function seedAccountTimingLinks(smtp: SmtpCapture): Promise<AccountTimingLinks[]> {
  const admin = new Session();
  await admin.request('POST', '/auth/sign-in', administrator);
  await admin.request('GET', '/me');
  const anonymous = new Session();
  const fixtures = [];
  for (let sample = 1; sample <= timingSamples; sample++) {
    const email = `activate-${sample}@e2e.example.org`;
    const recoveryEmail = `recover-${sample}@e2e.example.org`;
    await admin.request('POST', '/members/invitations', {
      email,
      displayName: `Activation Fixture ${sample}`,
      isAdministrator: false,
    });
    await admin.request('POST', '/members/invitations', {
      email: recoveryEmail,
      displayName: `Recovery Fixture ${sample}`,
      isAdministrator: false,
    });
    const activation = await smtp.waitForLink(recoveryEmail, '/invitations');
    await anonymous.request('POST', `/auth/invitations/${encodeURIComponent(activation)}/activate`, {
      password: 'temporary account password',
    });
    await anonymous.request('POST', '/auth/recovery', { email: recoveryEmail });
    fixtures.push({
      email,
      invitation: await smtp.waitForUrl(email, '/invitations'),
      recovery: await smtp.waitForUrl(recoveryEmail, '/recovery'),
    });
  }
  return fixtures;
}

async function seedTimingFixtures(postgres: StartedTestContainer): Promise<void> {
  const { exitCode, output } = await postgres.exec([
    'psql',
    '-U',
    'herberger',
    '-d',
    'herberger',
    '-v',
    'ON_ERROR_STOP=1',
    '-c',
    `
      WITH team AS (
        INSERT INTO app.team (id, name, created_at)
        VALUES (gen_random_uuid(), 'Timing Fixtures', now())
        RETURNING id
      ), match AS (
        INSERT INTO app.match (id, team_id, title, created_by, created_at)
        VALUES (gen_random_uuid(), (SELECT id FROM team), 'Timing Match',
                (SELECT id FROM app.member WHERE display_name = 'Casey Coach'), now())
        RETURNING id, created_by
      ), videos AS (
        INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key,
                               inspection_state, size_bytes, created_at)
        SELECT gen_random_uuid(), match.id, match.created_by, 'timing-' || sample || '.mkv',
               'timing/source/' || sample, 'timing/playback/' || sample, 'accepted', 1, now()
        FROM match CROSS JOIN generate_series(1, ${timingSamples}) AS sample
        RETURNING id, uploaded_by
      ), analyses AS (
        INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
        SELECT gen_random_uuid(), id, uploaded_by, 'completed', now(), now() FROM videos
        RETURNING id
      ), jobs AS (
        INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu,
                             state, attempt_count, created_at)
        SELECT gen_random_uuid(), id, 'render', 1, 128, false, 'succeeded', 1, now() FROM analyses
        RETURNING id, analysis_id
      ), manager AS (
        INSERT INTO app.staff_manager (id, display_name, contact_email, secret_hash, status, registered_by, registered_at)
        VALUES (gen_random_uuid(), 'Timing Fixture Manager', 'fixture@e2e.example.org', uuid_send(gen_random_uuid()),
                'active', (SELECT id FROM app.member WHERE is_administrator), now())
        RETURNING id
      ), attempts AS (
        INSERT INTO app.job_attempt (id, job_id, attempt_number, manager_id, credential_hash, claimed_at, ended_at, result)
        SELECT gen_random_uuid(), jobs.id, 1, manager.id, uuid_send(gen_random_uuid()), now(), now(), 'succeeded'
        FROM jobs CROSS JOIN manager
        RETURNING id, job_id
      )
      INSERT INTO app.artifact (id, analysis_id, job_attempt_id, kind, object_key, content_type, size_bytes, created_at)
      SELECT gen_random_uuid(), jobs.analysis_id, attempts.id, 'overlay-video', 'timing/artifact/' || attempts.id,
             'video/mp4', 1, now()
      FROM attempts JOIN jobs ON jobs.id = attempts.job_id;

      WITH match AS (
        SELECT id, created_by FROM app.match WHERE title = 'Timing Match'
      ), video AS (
        INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, playback_key, inspection_state,
                               size_bytes, created_at)
        SELECT gen_random_uuid(), id, created_by, 'failed-analysis.mkv', 'fixture/failed-source',
               'fixture/failed-playback', 'accepted', 1, now()
        FROM match
        RETURNING id, uploaded_by
      ), analysis AS (
        INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, failure_reason, created_at)
        SELECT gen_random_uuid(), id, uploaded_by, 'failed', now(), 'The detection job failed.', now() FROM video
        RETURNING id, failure_reason
      )
      INSERT INTO app.email_delivery (id, template, recipient, model, status, next_attempt_at, created_at)
      SELECT gen_random_uuid(), 'job-failed', '${administrator.email}',
             jsonb_build_object('analysisId', id, 'jobKind', 'detection', 'attemptCount', '3', 'failureReason', failure_reason),
             'queued', now(), now()
      FROM analysis;

      INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
      SELECT gen_random_uuid(), 'manager-revoked', 'retry-' || sample || '@e2e.example.org',
             '{"managerName":"Timing Fixture"}', 'failed', 3, 'Relay unavailable.', now()
      FROM generate_series(1, ${timingSamples}) AS sample;
    `,
  ]);
  if (exitCode !== 0) {
    throw new Error(`Seeding timing fixtures failed: ${output}`);
  }
}
