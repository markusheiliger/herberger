import { browser } from 'k6/browser';
import { test } from 'k6/execution';
import http from 'k6/http';
import { Trend } from 'k6/metrics';

const base = __ENV.HERBERGER_URL;
const videoId = __ENV.HERBERGER_VIDEO_ID;
const insecure = __ENV.HERBERGER_INSECURE_TLS === 'true';
const playback = new Trend('playback_start_ms', true);
const seek = new Trend('seek_start_ms', true);

export const options = {
  insecureSkipTLSVerify: insecure,
  scenarios: {
    coach: {
      executor: 'shared-iterations',
      vus: 1,
      iterations: 3,
      options: { browser: { type: 'chromium' } },
    },
  },
  thresholds: { playback_start_ms: ['max<=2000'], seek_start_ms: ['max<=2000'] },
};

export function setup() {
  const email = __ENV.HERBERGER_COACH_EMAIL;
  const password = __ENV.HERBERGER_COACH_PASSWORD;
  if (!base || !email || !password || !videoId) {
    throw new Error('Set HERBERGER_URL, HERBERGER_COACH_EMAIL, HERBERGER_COACH_PASSWORD and HERBERGER_VIDEO_ID.');
  }
  const response = http.post(`${base}/api/client/v1/auth/token`, JSON.stringify({ email, password }), {
    headers: { 'Content-Type': 'application/json' },
  });
  if (response.status !== 200) throw new Error(`Coach sign-in failed (${response.status}).`);
  return response.json('accessToken');
}

export default async function (token) {
  const context = await browser.newContext({
    ignoreHTTPSErrors: insecure,
    extraHTTPHeaders: { Authorization: `Bearer ${token}` },
  });
  try {
    const page = await context.newPage();
    await page.goto(`${base}/health/ready`);
    const timings = await page.evaluate(async (src) => {
      const video = document.createElement('video');
      video.muted = true;
      video.preload = 'none';
      document.body.replaceChildren(video);

      const measure = (start, target = 0) => new Promise((resolve, reject) => {
        const began = performance.now();
        const timer = setTimeout(() => reject(new Error('No video frame within 2 seconds')), 2000);
        const failed = () => {
          clearTimeout(timer);
          reject(new Error(`Playback failed: ${video.error?.message}`));
        };
        video.addEventListener('error', failed, { once: true });
        const onFrame = (_, frame) => {
          if (Math.abs(frame.mediaTime - target) > 0.2 || video.seeking) {
            video.requestVideoFrameCallback(onFrame);
            return;
          }
          clearTimeout(timer);
          video.removeEventListener('error', failed);
          resolve(performance.now() - began);
        };
        video.requestVideoFrameCallback(onFrame);
        start().catch(reject);
      });

      const start = await measure(() => {
        video.src = src;
        return video.play();
      });
      const seeks = [];
      for (const fraction of [0.75, 0.25, 0.9]) {
        const target = video.duration * fraction;
        seeks.push(await measure(async () => { video.currentTime = target; }, target));
      }
      return { start, seeks };
    }, `${base}/api/client/v1/videos/${videoId}/playback`);
    playback.add(timings.start);
    for (const duration of timings.seeks) seek.add(duration);
  } catch (error) {
    test.abort(`Authenticated playback or seek failed: ${error}`);
  } finally {
    await context.close();
  }
}
