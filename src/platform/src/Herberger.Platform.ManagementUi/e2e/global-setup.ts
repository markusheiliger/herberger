import { spawn, spawnSync, type ChildProcess } from 'node:child_process';
import { existsSync, mkdtempSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { request } from '@playwright/test';
import { GenericContainer, Wait, type StartedTestContainer } from 'testcontainers';
import { administrator, baseURL, coach } from './environment';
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
    writeFileSync(path.join(secrets, name), value);
  }

  const env: NodeJS.ProcessEnv = {
    ...process.env,
    ASPNETCORE_ENVIRONMENT: 'Testing',
    DOTNET_ENVIRONMENT: 'Testing',
    ASPNETCORE_URLS: baseURL,
    Kestrel__Certificates__Default__Path: certificate,
    Kestrel__Certificates__Default__Password: certificatePassword,
    HERBERGER_SECRETS_DIR: secrets,
    Herberger__Testing__UtcNow: process.env.HERBERGER_E2E_UTC_NOW ?? '2026-12-21T09:00:00Z',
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
  globalThis.herbergerE2e = { postgres, rustfs, smtp, platform, secrets };
  process.env.HERBERGER_E2E_POSTGRES_CONTAINER = postgres.getId();

  await waitUntilReady(platform, () => output);
  await seed(smtp);

  const browserSession = await request.newContext({ baseURL, ignoreHTTPSErrors: true });
  try {
    const signIn = await browserSession.post('/api/management/v1/auth/sign-in', { data: administrator });
    if (!signIn.ok()) {
      throw new Error(`Seeding the browser session failed: ${signIn.status()}`);
    }
    const me = await browserSession.get('/api/management/v1/me');
    if (!me.ok()) {
      throw new Error(`Seeding the browser session antiforgery cookie failed: ${me.status()}`);
    }
    const storageState = path.join(secrets, 'session.json');
    await browserSession.storageState({ path: storageState });
    process.env.HERBERGER_E2E_ADMIN_STORAGE = storageState;
  } finally {
    await browserSession.dispose();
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
