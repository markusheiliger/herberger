import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { existsSync, mkdirSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { GenericContainer, Wait, type StartedTestContainer } from 'testcontainers';
import { administrator, baseURL, coach, e2ePort, failedDeliveryRecipient, mediaFixture } from './environment';
import { SmtpCapture } from './smtp-capture';

const here = path.dirname(fileURLToPath(import.meta.url));
const apiDirectory = path.resolve(here, '../../Herberger.Platform.Api');

export interface E2eState {
  postgres: StartedTestContainer;
  rustfs: StartedTestContainer;
  smtp: SmtpCapture;
  platform: ChildProcess;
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
    new GenericContainer('postgres:17-alpine')
      .withEnvironment({ POSTGRES_USER: 'herberger', POSTGRES_PASSWORD: 'e2e-postgres', POSTGRES_DB: 'herberger' })
      .withExposedPorts(5432)
      .withWaitStrategy(Wait.forLogMessage(/database system is ready to accept connections/, 2))
      .start(),
    new GenericContainer('rustfs/rustfs:latest')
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
  mkdirSync(secrets, { recursive: true });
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
    ASPNETCORE_ENVIRONMENT: 'Production',
    HERBERGER_SECRETS_DIR: secrets,
    Herberger__Https__Port: String(e2ePort),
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
  globalThis.herbergerE2e = { postgres, rustfs, smtp, platform };

  await waitUntilReady(platform, () => output);
  await seed(smtp);
  await seedAdministrativeActions(postgres);
}

async function seedAdministrativeActions(postgres: StartedTestContainer): Promise<void> {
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
      INSERT INTO app.email_delivery (id, template, recipient, model, status, attempt_count, last_error, created_at)
      VALUES (gen_random_uuid(), 'manager-revoked', '${failedDeliveryRecipient}', '{"managerName":"Seeded rig"}',
              'failed', 3, 'The relay did not accept the message.', now());

      WITH team AS (
        INSERT INTO app.team (id, name, created_at)
        VALUES (gen_random_uuid(), 'Keyboard Club', now()) RETURNING id
      ), match AS (
        INSERT INTO app.match (id, team_id, title, created_by, created_at)
        SELECT gen_random_uuid(), team.id, '${mediaFixture.matchTitle}', member.id, now()
        FROM team CROSS JOIN app.member WHERE member.email = '${coach.email}' RETURNING id, created_by
      )
      INSERT INTO app.video (id, match_id, uploaded_by, original_file_name, source_key, inspection_state,
                            rejection_reason, size_bytes, created_at)
      SELECT gen_random_uuid(), id, created_by, '${mediaFixture.fileName}', 'fixtures/keyboard-cup.mp4', 'rejected',
             'The video could not be read. Upload it again.', 1024, now() FROM match;
    `,
  ]);
  if (exitCode !== 0) {
    throw new Error(`Seeding administrative actions failed:\n${output}`);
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
