// SC-005 budget (research R16): a range read of an accepted video returns its first byte within 500 ms.
// Seeks are random 1 MiB ranges through the Platform's authenticated playback endpoint.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { browser } from 'k6/browser';
import { Rate, Trend } from 'k6/metrics';
import { base, client, expect, json, management, signIn } from './seed.js';

const video = open(__ENV.HERBERGER_VIDEO_FILE, 'b');
const chunk = 1024 * 1024;
const firstByte = new Trend('range_first_byte_ms', true);
const playbackStart = new Trend('playback_start_ms', true);
const playbackSeek = new Trend('playback_seek_ms', true);
const playbackOk = new Rate('playback_ok');

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  setupTimeout: '2m',
  scenarios: {
    coaches: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
    playback: {
      executor: 'shared-iterations',
      exec: 'measurePlayback',
      vus: 1,
      iterations: 1,
      maxDuration: '30s',
      options: { browser: { type: 'chromium' } },
    },
  },
  thresholds: {
    range_first_byte_ms: ['max<=500'],
    playback_start_ms: ['max<=2000'],
    playback_seek_ms: ['max<=2000'],
    playback_ok: ['rate==1'],
    checks: ['rate==1'],
  },
};

export function setup() {
  const { member, email, password, headers } = signIn();
  const { id: teamId, version } = expect(json('POST', `${management}/teams`, { name: `Media load ${Date.now()}` }, headers), 201, 'Create team').json();
  expect(json('PUT', `${management}/teams/${teamId}/coaches`, { memberIds: [member.id] }, {
    ...headers, 'If-Match': `"${version}"`,
  }), 200, 'Assign coach');
  const { accessToken } = expect(json('POST', `${client}/auth/token`, { email, password }), 200, 'Client sign-in').json();
  const auth = { Authorization: `Bearer ${accessToken}` };
  const { id: matchId } = expect(json('POST', `${client}/teams/${teamId}/matches`, { title: 'Performance match' }, auth), 201, 'Create match').json();
  const uploads = `${client}/matches/${matchId}/videos/uploads`;
  const { uploadId, partSizeBytes, partCount } = expect(json('POST', uploads, {
    fileName: 'fixture.mp4', contentType: 'video/mp4', sizeBytes: video.byteLength,
  }, auth), 201, 'Create upload').json();
  for (let part = 0; part < partCount; part++) {
    const body = video.slice(part * partSizeBytes, (part + 1) * partSizeBytes);
    expect(http.put(`${uploads}/${uploadId}/parts/${part + 1}`, body, {
      headers: { ...auth, 'Content-Type': 'application/octet-stream' },
    }), 204, 'Upload video part');
  }
  const { videoId } = expect(http.post(`${uploads}/${uploadId}/complete`, null, { headers: auth }), 202, 'Complete upload').json();
  const deadline = Date.now() + 90_000;
  let state;
  do {
    state = expect(http.get(`${client}/videos/${videoId}`, { headers: auth }), 200, 'Read inspection status').json();
    if (state.inspectionState !== 'pending') break;
    sleep(1);
  } while (Date.now() < deadline);
  if (state.inspectionState !== 'accepted') {
    throw new Error(`Video inspection ended in ${state.inspectionState}: ${state.rejectionReason || 'not accepted before the deadline'}.`);
  }

  const head = expect(http.get(`${client}/videos/${videoId}/playback`, {
    headers: { ...auth, Range: 'bytes=0-0' },
  }), 206, 'Probe playback size');
  const size = Number((head.headers['Content-Range'] || '').split('/')[1]);
  if (!Number.isSafeInteger(size) || size < 1) {
    throw new Error('Playback did not report a valid size.');
  }
  return { auth, size, videoId };
}

export default function ({ auth, size, videoId }) {
  const start = Math.floor(Math.random() * (Math.max(0, size - chunk) + 1));
  const end = Math.min(size - 1, start + chunk - 1);
  const response = http.get(`${client}/videos/${videoId}/playback`, {
    headers: { ...auth, Range: `bytes=${start}-${end}` },
    responseType: 'none',
    tags: { action: 'range', name: 'Video range read' },
  });
  firstByte.add(response.timings.blocked + response.timings.sending + response.timings.waiting);
  check(response, {
    'requested partial content': (r) =>
      r.status === 206 && r.headers['Content-Range'] === `bytes ${start}-${end}/${size}`,
  });
}

export async function measurePlayback({ auth, videoId }) {
  let page;
  let measured = false;
  try {
    page = await browser.newPage({ ignoreHTTPSErrors: __ENV.HERBERGER_INSECURE_TLS === 'true' });
    await page.goto(`${base}/health/live`);
    await page.setExtraHTTPHeaders(auth);
    const metrics = await page.evaluate(async (playbackUrl) => {
      const video = document.createElement('video');
      video.muted = true;
      video.preload = 'none';
      document.body.append(video);

      const measure = (name, begin) => new Promise((resolve, reject) => {
        const timer = setTimeout(() => settle(new Error(`Timed out waiting for '${name}'.`)), 5000);
        const started = performance.now();
        const ready = () => settle();
        const failed = () => settle(new Error(`Video playback failed (media error ${video.error?.code}).`));
        function settle(error) {
          clearTimeout(timer);
          video.removeEventListener(name, ready);
          video.removeEventListener('error', failed);
          if (error) reject(error);
          else resolve(performance.now() - started);
        }
        video.addEventListener(name, ready);
        video.addEventListener('error', failed);
        Promise.resolve().then(begin).catch(settle);
      });

      const start = await measure('playing', () => {
        video.src = playbackUrl;
        return video.play();
      });
      if (!Number.isFinite(video.duration) || video.duration < 10) {
        throw new Error('Expected an accepted video at least ten seconds long.');
      }
      video.pause();
      const target = video.duration * 0.8;
      const seek = await measure('seeked', () => {
        video.currentTime = target;
      });
      if (Math.abs(video.currentTime - target) > 0.1 || video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) {
        throw new Error('Seeking did not make the requested video frame available.');
      }
      return { start, seek };
    }, `${client}/videos/${videoId}/playback`);
    playbackStart.add(metrics.start);
    playbackSeek.add(metrics.seek);
    console.log(`Authenticated playback started in ${metrics.start.toFixed(1)} ms; seek completed in ${metrics.seek.toFixed(1)} ms.`);
    measured = true;
  } finally {
    playbackOk.add(measured);
    if (page) await page.close();
  }
}
