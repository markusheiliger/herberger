import { execFileSync } from 'node:child_process';
import { open } from 'node:fs/promises';
import { basename } from 'node:path';
import { expect, test, type APIRequestContext, type APIResponse } from '@playwright/test';

const budget = 1024 ** 3;
const client = '/api/client/v1';

function required(name: string) {
  const value = process.env[name];
  if (!value) {
    throw new Error(`Set ${name} to run the Platform memory check.`);
  }
  return value;
}

function docker(...args: string[]) {
  return execFileSync('docker', args, { encoding: 'utf8', timeout: 15_000 }).trim();
}

function memory(container: string) {
  const [peak, limit, ...events] = docker(
    'exec',
    container,
    'cat',
    '/sys/fs/cgroup/memory.peak',
    '/sys/fs/cgroup/memory.max',
    '/sys/fs/cgroup/memory.events',
  ).split('\n');
  if (!/^\d+$/.test(peak) || !/^\d+$/.test(limit)) {
    throw new Error('Run with a numeric memory limit on a Linux cgroup v2 Docker stamp.');
  }
  const counters = new Map(
    events.map((event) => {
      const [name, value] = event.split(' ');
      return [name, value] as const;
    }),
  );
  const limitHits = counters.get('max');
  const oom = counters.get('oom');
  const oomKills = counters.get('oom_kill');
  if ([limitHits, oom, oomKills].some((value) => value === undefined || !/^\d+$/.test(value))) {
    throw new Error('Could not read cgroup memory pressure and OOM counters.');
  }
  return {
    peak: Number(peak),
    limit: Number(limit),
    limitHits: Number(limitHits),
    oom: Number(oom),
    oomKills: Number(oomKills),
  };
}

async function json<T>(response: APIResponse, expected: number, action: string): Promise<T> {
  try {
    expect(response.status(), action).toBe(expected);
    return (await response.json()) as T;
  } finally {
    await response.dispose();
  }
}

async function upload(request: APIRequestContext, headers: Record<string, string>, filePath: string, matchId: string) {
  const source = await open(filePath, 'r');
  try {
    const { size } = await source.stat();
    const path = `${client}/matches/${encodeURIComponent(matchId)}/videos/uploads`;
    const { uploadId, partSizeBytes } = await json<{ uploadId: string; partSizeBytes: number }>(
      await request.post(path, {
        headers,
        data: { fileName: basename(filePath), sizeBytes: size, contentType: 'video/x-matroska' },
      }),
      201,
      'Create intake upload',
    );
    expect(partSizeBytes).toBeGreaterThan(0);
    for (let offset = 0, part = 1; offset < size; part++, offset += partSizeBytes) {
      const data = Buffer.alloc(Math.min(size - offset, partSizeBytes));
      const { bytesRead } = await source.read(data, { position: offset });
      expect(bytesRead, 'Read a complete upload part').toBe(data.length);
      const sent = await request.put(`${path}/${uploadId}/parts/${part}`, {
        headers: { ...headers, 'Content-Type': 'application/octet-stream' },
        data,
      });
      expect(sent.status(), `Upload part ${part}`).toBe(204);
      await sent.dispose();
    }
    return (
      await json<{ videoId: string }>(
        await request.post(`${path}/${uploadId}/complete`, { headers }),
        202,
        'Start video intake',
      )
    ).videoId;
  } finally {
    await source.close();
  }
}

test('Platform container stays within 1 GiB during range reads and video intake', async ({ request }) => {
  const name = required('HERBERGER_PLATFORM_CONTAINER');
  const filePath = required('HERBERGER_INTAKE_MKV');
  const matchId = required('HERBERGER_MATCH_ID');
  const videoId = encodeURIComponent(required('HERBERGER_VIDEO_ID'));
  const container = docker('inspect', '--format', '{{.Id}}', name);
  const state = () =>
    docker('inspect', '--format', '{{.State.StartedAt}} {{.RestartCount}} {{.State.OOMKilled}}', container);
  const initialState = state();
  const before = memory(container);
  expect(before.limit, 'Compose applied the 1 GiB hard limit').toBe(budget);

  try {
    const { accessToken } = await json<{ accessToken: string }>(
      await request.post(`${client}/auth/token`, {
        data: { email: required('HERBERGER_COACH_EMAIL'), password: required('HERBERGER_COACH_PASSWORD') },
      }),
      200,
      'Coach sign-in',
    );
    const headers = { Authorization: `Bearer ${accessToken}` };
    const readRange = async () => {
      const response = await request.get(`${client}/videos/${videoId}/playback`, {
        headers: { ...headers, Range: 'bytes=0-1048575' },
        timeout: 10_000,
      });
      try {
        expect(response.status(), 'Read from the already accepted playback rendition').toBe(206);
      } finally {
        await response.dispose();
      }
    };
    await readRange();
    const intakeId = await upload(request, headers, filePath, matchId);
    // Keep reading while the Platform uses ffprobe and FFmpeg for the new video.
    await expect
      .poll(
        async () => {
          const [, video] = await Promise.all([
            readRange(),
            request
              .get(`${client}/videos/${intakeId}`, { headers })
              .then((response) => json<{ inspectionState: string }>(response, 200, 'Check video intake status')),
          ]);
          return video.inspectionState;
        },
        { message: 'Video intake must inspect and prepare the representative clip', timeout: 180_000 },
      )
      .toBe('accepted');
  } finally {
    const after = memory(container);
    const finalState = state();
    console.log(`Platform cgroup peak: ${after.peak} bytes (${(after.peak / 1024 ** 2).toFixed(1)} MiB)`);
    expect.soft(finalState, 'Platform did not restart or get OOM-killed').toBe(initialState);
    expect.soft(after.peak, 'Peak includes native FFmpeg and ffprobe memory').toBeLessThanOrEqual(budget);
    expect.soft(after.limitHits, 'Container did not hit its hard limit').toBe(before.limitHits);
    expect.soft(after.oom, 'No container OOM events').toBe(before.oom);
    expect.soft(after.oomKills, 'No process in the cgroup was OOM-killed').toBe(before.oomKills);
  }
});
