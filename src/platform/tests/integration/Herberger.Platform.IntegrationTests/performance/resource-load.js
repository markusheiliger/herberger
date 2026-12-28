import http from 'k6/http';
import { sleep } from 'k6';
import {
  administrator, base, bearer, createMatch, insecureSkipTLSVerify, management, prepareUpload, request, videoStatus,
} from './seed.js';

const fixture = open(__ENV.HERBERGER_VIDEO_FILE, 'b');
const staff = '/api/staff/v1/manager';

export const options = {
  insecureSkipTLSVerify,
  setupTimeout: '4m',
  batch: 10,
  batchPerHost: 10,
  scenarios: { intake: { executor: 'shared-iterations', vus: 1, iterations: 1, maxDuration: '2m' } },
};

export function setup() {
  const admin = administrator();
  const match = createMatch(admin);
  const managers = Array.from({ length: 10 }, (_, i) => {
    const { id, secret } = request('POST', `${management}/staff-managers`, 201, {
      displayName: `Performance Manager ${i + 1}`,
      contactEmail: `manager${i + 1}@example.org`,
    }, admin.headers, admin.jar).json();
    if (request('GET', `${staff}/me`, 200, null, bearer(secret)).json('id') !== id) {
      throw new Error('Staff Manager registration does not match its authenticated identity.');
    }
    return { id, secret };
  });
  if (new Set(managers.map(({ id }) => id)).size !== 10) throw new Error('Expected ten distinct Staff Managers.');
  const uploads = Array.from({ length: 4 }, () => prepareUpload(match, fixture));
  return { accessToken: match.accessToken, uploads, managers };
}

export default function ({ accessToken, uploads, managers }) {
  const videos = http.batch(uploads.map((path) => ({
    method: 'POST', url: `${base}${path}`, params: { headers: bearer(accessToken) },
  }))).map((response) => {
    if (response.status !== 202) throw new Error(`Intake completion returned HTTP ${response.status}.`);
    return response.json('videoId');
  });
  const batch = managers.map(({ secret }) => ({
    method: 'GET', url: `${base}${staff}/jobs/available`, params: { headers: bearer(secret), responseType: 'none' },
  }));
  const deadline = Date.now() + 90000;
  while (Date.now() < deadline) {
    for (let i = 0; i < 5; i++) {
      const start = Date.now();
      const responses = http.batch(batch);
      const end = Date.now();
      if (responses.some((response) => response.status !== 200)) {
        throw new Error(`A Staff Manager's authenticated poll failed: ${responses.map((r) => r.status).join(', ')}.`);
      }
      // The runner correlates this interval with its timestamped process samples.
      console.log(`manager-batch ${start} ${end}`);
      sleep(0.02);
    }
    const states = videos.map((video) => videoStatus(accessToken, video));
    if (states.includes('rejected')) throw new Error('A concurrent intake fixture was rejected.');
    if (states.every((state) => state === 'accepted')) {
      console.log('intake-accepted');
      return;
    }
  }
  throw new Error('Concurrent intake did not finish within 90 seconds.');
}
