import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { GenericContainer, Wait, type StartedTestContainer } from 'testcontainers';
import {
  administrator,
  auditDenialPath,
  baseURL,
  coach,
  competingDelivery,
  deletionVideo,
  e2ePort,
  fixtureDelivery,
  fixtureJob,
  fixtureRenderJob,
  fixtureTime,
  fixtureVideo,
  keyboardMember,
  resultsJob,
  resultsVideo,
  settlementRenderJob,
  timingDelivery,
  timingJob,
  timingMember,
  timingRenderJob,
  timingVideo,
} from './environment';
import { SmtpCapture, waitForLink } from './smtp-capture';

const here = path.dirname(fileURLToPath(import.meta.url));
const apiDirectory = path.resolve(here, '../../Herberger.Platform.Api');

export interface E2eState {
  postgres: StartedTestContainer;
  rustfs: StartedTestContainer;
  smtp: SmtpCapture;
  init: ChildProcess;
  platform: ChildProcess;
  secrets: string;
}

declare global {
  var herbergerE2e: E2eState | undefined;
}

/**
 * Runs the Platform as a stamp does (T053): PostgreSQL and RustFS in containers, runtime secrets in files, the
 * supervised `initialize` step, and the Platform serving the built Management Web UI over HTTPS. The first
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

  const secrets = mkdtempSync(path.join(tmpdir(), 'herberger-e2e-'));
  const mailbox = path.join(secrets, 'mailbox');
  process.env.HERBERGER_E2E_MAILBOX = mailbox;
  const [postgres, rustfs, smtp] = await Promise.all([
    new GenericContainer('postgres:17-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325')
      .withEnvironment({ POSTGRES_USER: 'herberger', POSTGRES_PASSWORD: 'e2e-postgres', POSTGRES_DB: 'herberger' })
      .withExposedPorts(5432)
      .withWaitStrategy(Wait.forLogMessage(/database system is ready to accept connections/, 2))
      .start(),
    new GenericContainer('rustfs/rustfs@sha256:2b7ab5b97481d4670de29826b09999ec809ad94e1825cec39642023477742620')
      .withEnvironment({
        RUSTFS_ACCESS_KEY: 'e2e-access',
        RUSTFS_SECRET_KEY: 'e2e-secret-key',
        RUSTFS_VOLUMES: '/data',
      })
      .withExposedPorts(9000)
      .withWaitStrategy(Wait.forHttp('/health', 9000))
      .start(),
    SmtpCapture.start(mailbox),
  ]);

  const bootstrap = path.join(secrets, 'bootstrap');
  mkdirSync(bootstrap);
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
    writeFileSync(path.join(secrets, name), value);
  }

  const env: NodeJS.ProcessEnv = {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Testing',
    DOTNET_ENVIRONMENT: 'Testing',
    Herberger__Testing__UtcNow: fixtureTime,
    ASPNETCORE_URLS: `https://localhost:${e2ePort}`,
    ASPNETCORE_Kestrel__Certificates__Default__Path: certificate,
    ASPNETCORE_Kestrel__Certificates__Default__Password: certificatePassword,
    HERBERGER_SECRETS_DIR: secrets,
    Herberger__Bootstrap__Directory: bootstrap,
    Herberger__PublicBaseUrl: baseURL,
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
    Herberger__Email__PollInterval: '00:00:01',
  };

  const init = spawn('dotnet', [apiDll, 'supervise-initialize'], {
    cwd: apiDirectory,
    env,
    stdio: ['ignore', 'pipe', 'pipe'],
  });
  const platform = spawn('dotnet', [apiDll], { cwd: apiDirectory, env, stdio: ['ignore', 'pipe', 'pipe'] });
  let output = '';
  for (const child of [init, platform]) {
    child.stdout.on('data', (chunk: Buffer) => (output += chunk.toString()));
    child.stderr.on('data', (chunk: Buffer) => (output += chunk.toString()));
  }
  globalThis.herbergerE2e = { postgres, rustfs, smtp, init, platform, secrets };

  await waitUntilReady(platform, init, () => output);
  await seed();
  await seedAdministration(postgres);
  // Give the keyboard and axe checks a real audit entry on every fresh stamp.
  const denial = await fetch(`${baseURL}${auditDenialPath}`);
  if (denial.status !== 401) {
    throw new Error(`Seeding the access-denial audit failed: HTTP ${denial.status} (expected 401).`);
  }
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

async function waitUntilReady(platform: ChildProcess, init: ChildProcess, output: () => string): Promise<void> {
  const deadline = Date.now() + 90_000;
  while (Date.now() < deadline) {
    if (platform.exitCode !== null) {
      throw new Error(`The Platform exited with ${platform.exitCode}:\n${output()}`);
    }
    if (init.exitCode !== null) {
      throw new Error(`The initialization supervisor exited with ${init.exitCode}:\n${output()}`);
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

async function seed(): Promise<void> {
  const anonymous = new Session();
  const adminToken = await waitForLink(administrator.email, '/invitations');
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

  const coachToken = await waitForLink(coach.email, '/invitations');
  await anonymous.request('POST', `/auth/invitations/${encodeURIComponent(coachToken)}/activate`, {
    password: coach.password,
  });
  await admin.request('POST', '/members/invitations', { ...keyboardMember, isAdministrator: false });
  await admin.request('POST', '/members/invitations', { ...timingMember, isAdministrator: false });
}

async function seedAdministration(postgres: StartedTestContainer): Promise<void> {
  const { exitCode, output } = await postgres.exec([
    'psql',
    '-v',
    'ON_ERROR_STOP=1',
    '-U',
    'herberger',
    '-d',
    'herberger',
    '-c',
    `
      BEGIN;
      -- Keep the first two member pages stable when later invitations share the fixture clock.
      UPDATE app.member SET invited_at = TIMESTAMPTZ '${fixtureTime}' - INTERVAL '2 seconds'
      WHERE email = '${administrator.email}';
      UPDATE app.member SET invited_at = TIMESTAMPTZ '${fixtureTime}' - INTERVAL '1 second'
      WHERE email = '${coach.email}';
      INSERT INTO app.team (id, name, created_at)
      VALUES ('00000000-0000-4000-8000-000000000001', 'Training team', '${fixtureTime}');
      INSERT INTO app.match (id, team_id, title, created_by, created_at)
      SELECT '00000000-0000-4000-8000-000000000002', '00000000-0000-4000-8000-000000000001', 'Training match', id, '${fixtureTime}'
      FROM app.member WHERE email = '${coach.email}';
      INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, inspection_state, size_bytes, created_at)
      SELECT v.id::uuid, '00000000-0000-4000-8000-000000000002', m.id, v.name,
             'e2e/' || v.name, 'pending', 1024, '${fixtureTime}'
      FROM app.member m CROSS JOIN (VALUES
        ('00000000-0000-4000-8000-000000000003', '${fixtureVideo}'),
        ('00000000-0000-4000-8000-000000000013', '${timingVideo}'),
        ('00000000-0000-4000-8000-000000000023', '${deletionVideo}'),
        ('00000000-0000-4000-8000-000000000033', 'settlement.mp4'),
        ('00000000-0000-4000-8000-000000000043', '${resultsVideo}')
      ) v(id, name) WHERE m.email = '${coach.email}';
      INSERT INTO app.analysis (id, video_id, requested_by, stage, stage_changed_at, created_at)
      SELECT a.id::uuid, a.video_id::uuid, m.id, 'completed', '${fixtureTime}', '${fixtureTime}'
      FROM app.member m CROSS JOIN (VALUES
        ('00000000-0000-4000-8000-000000000004', '00000000-0000-4000-8000-000000000003'),
        ('00000000-0000-4000-8000-000000000014', '00000000-0000-4000-8000-000000000013'),
        ('00000000-0000-4000-8000-000000000024', '00000000-0000-4000-8000-000000000023'),
        ('00000000-0000-4000-8000-000000000034', '00000000-0000-4000-8000-000000000033'),
        ('00000000-0000-4000-8000-000000000044', '00000000-0000-4000-8000-000000000043')
      ) a(id, video_id) WHERE m.email = '${coach.email}';
      INSERT INTO app.job (id, analysis_id, kind, required_cpu_cores, required_memory_mib, requires_gpu, state, created_at)
      VALUES ('${fixtureJob}', '00000000-0000-4000-8000-000000000004', 'detection', 1, 1024, false, 'available', '${fixtureTime}'),
             ('${fixtureRenderJob}', '00000000-0000-4000-8000-000000000004', 'render', 1, 1024, false, 'available', '${fixtureTime}'),
             ('${timingJob}', '00000000-0000-4000-8000-000000000014', 'detection', 1, 1024, false, 'available', '${fixtureTime}'),
             ('${timingRenderJob}', '00000000-0000-4000-8000-000000000014', 'render', 1, 1024, false, 'available', '${fixtureTime}'),
             ('${settlementRenderJob}', '00000000-0000-4000-8000-000000000034', 'render', 1, 1024, false, 'available', '${fixtureTime}'),
             ('${resultsJob}', '00000000-0000-4000-8000-000000000044', 'detection', 1, 1024, false, 'available', '${fixtureTime}');
      INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
      VALUES ('00000000-0000-4000-8000-000000000005', 'manager-revoked', '${fixtureDelivery}',
              '{"managerName":"Revoked fixture Manager"}', 'failed', 3, 'Delivery uncertain', '${fixtureTime}'),
             ('00000000-0000-4000-8000-000000000008', 'manager-revoked', '${competingDelivery}',
              '{"managerName":"Competing fixture Manager"}', 'failed', 3, 'Delivery uncertain', '${fixtureTime}'),
             ('00000000-0000-4000-8000-000000000015', 'manager-revoked', '${timingDelivery}',
              '{"managerName":"Revoked timing fixture Manager"}', 'failed', 3, 'Delivery uncertain', '${fixtureTime}');
      COMMIT;
    `,
  ]);
  if (exitCode !== 0) {
    throw new Error(`Seeding administration fixtures failed: ${output}`);
  }
}
