import { randomUUID } from 'node:crypto';
import { expect, test, type Locator } from '@playwright/test';

const sampleCount = 20;

function required(name: string): string {
  const value = process.env[name];
  if (!value) {
    throw new Error(`Set ${name} to run this performance check.`);
  }
  return value;
}

function report(metric: string, samples: number[]) {
  const sorted = [...samples].sort((a, b) => a - b);
  const p95 = sorted[Math.ceil(sorted.length * 0.95) - 1];
  const max = sorted[sorted.length - 1];
  console.log(`${metric} (n=${samples.length}): p95=${p95.toFixed(1)} ms, max=${max.toFixed(1)} ms`);
  return { p95, max };
}

async function measureWrite(button: Locator, success: string) {
  const measurement = await button.evaluateHandle((element, expected) => {
    const result = new Promise<{ acknowledgement: number; completion: number }>((resolve, reject) => {
      element.addEventListener(
        'click',
        () => {
          const started = performance.now();
          let acknowledgement: number | undefined;
          function observe() {
            const elapsed = performance.now() - started;
            const completed = Array.from(document.querySelectorAll('[role="status"]')).some(
              (notice) => notice.textContent === expected && notice.checkVisibility(),
            );
            if (completed) {
              resolve({ acknowledgement: acknowledgement ?? elapsed, completion: elapsed });
            } else if (elapsed >= 10_000) {
              reject(new Error(`Did not see the success notice: ${expected}`));
            } else {
              if (element.getAttribute('aria-busy') === 'true' && element.checkVisibility()) {
                acknowledgement ??= elapsed;
              }
              requestAnimationFrame(observe);
            }
          }
          requestAnimationFrame(observe);
        },
        { capture: true, once: true },
      );
    });
    return { result };
  }, success);
  try {
    await button.click({ timeout: 10_000 });
    return await measurement.evaluate(({ result }) => result);
  } finally {
    await measurement.dispose();
  }
}

test('Management write acknowledgement and completion', async ({ page }) => {
  required('HERBERGER_URL');
  await page.goto('/sign-in');
  await page.getByLabel('Email address').fill(required('HERBERGER_ADMIN_EMAIL'));
  await page.getByLabel('Password').fill(required('HERBERGER_ADMIN_PASSWORD'));
  await page.getByRole('button', { name: 'Sign in' }).click();
  const teams = page.waitForResponse(
    (response) =>
      new URL(response.url()).pathname === '/api/management/v1/teams' && response.request().method() === 'GET',
  );
  await page.getByRole('link', { name: 'Teams' }).click();
  expect((await teams).status(), 'Load teams').toBe(200);
  await expect(page.getByText('Loading…', { exact: true })).toHaveCount(0, { timeout: 10_000 });

  const run = randomUUID().slice(0, 8);
  const creates = [];
  const archives = [];
  for (let i = 1; i <= sampleCount; i++) {
    const name = `Performance ${run} ${i}`;
    await page.getByLabel('Team name').fill(name);
    creates.push(await measureWrite(page.getByRole('button', { name: 'Create team' }), `${name} is created.`));
    await page.getByRole('button', { name: `Archive team ${name}` }).click({ timeout: 10_000 });
    archives.push(
      await measureWrite(
        page.getByRole('dialog', { name: 'Archive team' }).getByRole('button', { name: 'Archive team' }),
        `${name} is archived.`,
      ),
    );
  }

  for (const [action, samples] of [
    ['Create team', creates],
    ['Archive team', archives],
  ] as const) {
    const ack = report(
      `${action} acknowledgement`,
      samples.map((sample) => sample.acknowledgement),
    );
    const done = report(
      `${action} completion`,
      samples.map((sample) => sample.completion),
    );
    expect.soft(ack.max, `${action}: every acknowledgement within 100 ms`).toBeLessThanOrEqual(100);
    expect.soft(done.p95, `${action}: 95% of completions within 1 s`).toBeLessThanOrEqual(1_000);
  }
});

test('accepted video playback start and seek completion', async ({ page, request }) => {
  const baseURL = required('HERBERGER_URL');
  const token = await request.post('/api/client/v1/auth/token', {
    data: { email: required('HERBERGER_COACH_EMAIL'), password: required('HERBERGER_COACH_PASSWORD') },
  });
  expect(token.status(), 'Coach sign-in').toBe(200);
  const { accessToken } = (await token.json()) as { accessToken: string };
  const videoPath = `/api/client/v1/videos/${encodeURIComponent(required('HERBERGER_VIDEO_ID'))}`;
  const headers = { Authorization: `Bearer ${accessToken}` };
  const descriptor = await request.get(videoPath, { headers });
  expect(descriptor.status(), 'Coach can read the video descriptor').toBe(200);
  const video = (await descriptor.json()) as { inspectionState: string; durationMs: number };
  expect(video.inspectionState).toBe('accepted');
  expect(video.durationMs, 'Use an accepted video at least 30 seconds long').toBeGreaterThanOrEqual(30_000);

  await page.goto('/sign-in');
  const playbackUrl = new URL(`${videoPath}/playback`, baseURL).href;
  // Routing disables Chromium's HTTP cache. Continue requests without reading or buffering the media body.
  await page.route(playbackUrl, (route) =>
    route.continue({ headers: { ...route.request().headers(), authorization: headers.Authorization } }),
  );
  await page.setContent('<video width="640" height="360" muted playsinline></video>');

  const starts = [];
  const seeks = [];
  for (let i = 0; i < sampleCount; i++) {
    const sample = await test.step(
      `Playback sample ${i + 1}`,
      () =>
        page.locator('video').evaluate(
          async (element, { playbackUrl, fraction }) => {
            if (!(element instanceof HTMLVideoElement)) {
              throw new Error('The playback fixture must be a video element.');
            }
            const video = element;
            function presentedFrame(target?: number): Promise<void> {
              return new Promise((resolve) => {
                function frame(_now: number, metadata: VideoFrameCallbackMetadata) {
                  if (target === undefined || Math.abs(metadata.mediaTime - target) <= 0.25) {
                    resolve();
                  } else {
                    video.requestVideoFrameCallback(frame);
                  }
                }
                video.requestVideoFrameCallback(frame);
              });
            }

            const playStart = performance.now();
            const firstFrame = presentedFrame();
            video.src = playbackUrl;
            await Promise.all([firstFrame, video.play()]);
            const start = performance.now() - playStart;
            const target = video.duration * fraction;
            const sought = new Promise<void>((resolve) =>
              video.addEventListener('seeked', () => resolve(), { once: true }),
            );
            const seekStart = performance.now();
            video.currentTime = target;
            await Promise.all([sought, presentedFrame(target)]);
            const seek = performance.now() - seekStart;
            video.pause();
            video.removeAttribute('src');
            video.load();
            return { start, seek };
          },
          { playbackUrl, fraction: 0.7 + (0.25 * i) / (sampleCount - 1) },
        ),
      { timeout: 12_000 },
    );
    starts.push(sample.start);
    seeks.push(sample.seek);
  }
  expect.soft(report('Playback start', starts).max, 'Every playback start within 2 s').toBeLessThanOrEqual(2_000);
  expect.soft(report('Seek completion', seeks).max, 'Every seek within 2 s').toBeLessThanOrEqual(2_000);
});
