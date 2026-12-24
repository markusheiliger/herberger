// SC-005 budget (research R16): a range read of an accepted video returns its first byte within 500 ms.
// Seeks are random 1 MiB ranges through the Platform's authenticated playback endpoint.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend } from 'k6/metrics';

const base = __ENV.HERBERGER_URL;
const email = __ENV.HERBERGER_ADMIN_EMAIL;
const password = __ENV.HERBERGER_ADMIN_PASSWORD;
const management = `${base}/api/management/v1`;
const client = `${base}/api/client/v1`;
const clip = __ENV.HERBERGER_VIDEO_FILE ? open(__ENV.HERBERGER_VIDEO_FILE, 'b') : null;
const firstByte = new Trend('media_range_first_byte', true);
const chunk = 1024 * 1024;

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  setupTimeout: '3m',
  scenarios: {
    coaches: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    media_range_first_byte: ['max<=500'],
    checks: ['rate==1'],
  },
};

function requireStatus(response, status, step) {
  if (response.status !== status) {
    throw new Error(`${step}: expected HTTP ${status}, received ${response.status}.`);
  }
  return response;
}

function jsonRequest(method, url, payload, status, step, headers = {}) {
  return requireStatus(http.request(method, url, JSON.stringify(payload), {
    headers: { 'Content-Type': 'application/json', ...headers },
  }), status, step);
}

export function setup() {
  if (!base || !email || !password || !clip?.byteLength) {
    throw new Error('Set HERBERGER_URL, HERBERGER_ADMIN_EMAIL, HERBERGER_ADMIN_PASSWORD and HERBERGER_VIDEO_FILE.');
  }

  const memberId = jsonRequest('POST', `${management}/auth/sign-in`, { email, password }, 200, 'Management sign-in').json('id');
  requireStatus(http.get(`${management}/me`), 200, 'Get Management antiforgery token');
  const csrf = { 'X-XSRF-TOKEN': http.cookieJar().cookiesForURL(`${management}/teams`)['XSRF-TOKEN'][0] };
  const team = jsonRequest('POST', `${management}/teams`, {
    name: `Performance team ${Date.now()}`,
  }, 201, 'Create team', csrf);
  const teamId = team.json('id');
  const etag = team.headers.Etag;
  if (!etag) throw new Error('Create team: response did not include an ETag.');
  jsonRequest('PUT', `${management}/teams/${teamId}/coaches`, {
    memberIds: [memberId],
  }, 200, 'Assign coach', { ...csrf, 'If-Match': etag });

  const accessToken = jsonRequest('POST', `${client}/auth/token`, { email, password }, 200, 'Client sign-in').json('accessToken');
  const auth = { Authorization: `Bearer ${accessToken}` };
  const matchId = jsonRequest('POST', `${client}/teams/${teamId}/matches`, {
    title: 'Performance match',
  }, 201, 'Create match', auth).json('id');
  const uploads = `${client}/matches/${matchId}/videos/uploads`;
  const { uploadId, partSizeBytes, partCount } = jsonRequest('POST', uploads, {
    fileName: 'performance.mp4', sizeBytes: clip.byteLength, contentType: 'video/mp4',
  }, 201, 'Start video upload', auth).json();
  for (let part = 0; part < partCount; part++) {
    const start = part * partSizeBytes;
    requireStatus(http.put(`${uploads}/${uploadId}/parts/${part + 1}`, clip.slice(start, start + partSizeBytes), {
      headers: { ...auth, 'Content-Type': 'application/octet-stream' },
    }), 204, 'Upload video part');
  }
  const videoId = requireStatus(http.post(`${uploads}/${uploadId}/complete`, null, {
    headers: auth,
  }), 202, 'Complete video upload').json('videoId');
  const video = `${client}/videos/${videoId}`;
  const deadline = Date.now() + 90_000;
  let state;
  do {
    state = requireStatus(http.get(video, { headers: auth }), 200, 'Check inspection').json('inspectionState');
    if (state === 'pending') sleep(1);
  } while (state === 'pending' && Date.now() < deadline);
  if (state !== 'accepted') throw new Error(`Video inspection did not accept the fixture: ${state}.`);

  const playback = `${video}/playback`;
  const probe = requireStatus(http.get(playback, {
    headers: { ...auth, Range: 'bytes=0-0' },
  }), 206, 'Probe playback size');
  const size = Number(String(probe.headers['Content-Range'] || '').split('/')[1]);
  if (!Number.isSafeInteger(size) || size < 1) {
    throw new Error('Playback did not return a valid size.');
  }

  console.log(`HERBERGER_ACCEPTED_PLAYBACK=${playback}`);
  return { accessToken, playback, size };
}

export default function ({ accessToken, playback, size }) {
  const start = Math.floor(Math.random() * size);
  const end = Math.min(size - 1, start + chunk - 1);
  const response = http.get(playback, {
    headers: { Authorization: `Bearer ${accessToken}`, Range: `bytes=${start}-${end}` },
    responseType: 'none',
  });
  check(response, {
    'requested partial content': (r) => r.status === 206 && r.headers['Content-Range'] === `bytes ${start}-${end}/${size}`,
  });
  const { connecting, tls_handshaking, sending, waiting } = response.timings;
  firstByte.add(connecting + tls_handshaking + sending + waiting);
}
