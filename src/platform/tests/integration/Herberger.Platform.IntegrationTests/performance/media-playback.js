import { browser } from 'k6/browser';
import { Counter, Trend } from 'k6/metrics';
import { base, bearer, client, insecureSkipTLSVerify, seedPlayback } from './seed.js';

const fixture = open(__ENV.HERBERGER_VIDEO_FILE, 'b');
const playback = new Trend('media_playback_start', true);
const seek = new Trend('media_seek_start', true);
const frames = new Counter('media_measured_frames');

export const options = {
  insecureSkipTLSVerify,
  scenarios: {
    playback: {
      executor: 'shared-iterations', vus: 1, iterations: 1, options: { browser: { type: 'chromium' } },
    },
  },
  thresholds: {
    media_playback_start: ['max<=2000'],
    media_seek_start: ['max<=2000'],
    media_measured_frames: ['count==4'],
  },
};

export function setup() {
  return seedPlayback(fixture);
}

export default async function ({ accessToken, videoId }) {
  const context = await browser.newContext({
    extraHTTPHeaders: bearer(accessToken),
    ignoreHTTPSErrors: insecureSkipTLSVerify,
  });
  try {
    const page = await context.newPage();
    const response = await page.goto(base);
    if (response.status() !== 200) throw new Error(`The stamp's UI returned HTTP ${response.status()}.`);
    const timings = await page.evaluate(async (path) => {
      const video = document.createElement('video');
      video.muted = true;
      video.width = 320;
      document.body.append(video);

      function firstFrame(start, target) {
        return new Promise((resolve, reject) => {
          const timeout = setTimeout(() => reject(new Error('No decoded video frame within 6 seconds.')), 6000);
          const onFrame = (now, frame) => {
            if (video.seeking || (target !== undefined && Math.abs(frame.mediaTime - target) > 0.5)) {
              video.requestVideoFrameCallback(onFrame);
            } else {
              clearTimeout(timeout);
              resolve(now - start);
            }
          };
          video.requestVideoFrameCallback(onFrame);
        });
      }

      const start = performance.now();
      video.src = path;
      const [playbackMs] = await Promise.all([firstFrame(start), video.play()]);
      if (!Number.isFinite(video.duration) || video.duration < 4) throw new Error('Expected at least four seconds of video.');
      const seeks = [];
      for (const fraction of [0.75, 0.25, 0.55]) {
        const target = video.duration * fraction;
        const startSeek = performance.now();
        video.currentTime = target;
        seeks.push(await firstFrame(startSeek, target));
      }
      return { playbackMs, seeks };
    }, `${client}/videos/${videoId}/playback`);

    playback.add(timings.playbackMs);
    for (const elapsed of timings.seeks) seek.add(elapsed);
    frames.add(1 + timings.seeks.length);
  } finally {
    await context.close();
  }
}
