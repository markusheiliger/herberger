// SC-005 budget (research R16): a range read of an accepted video returns its first byte within 500 ms.
// Seeks are random 1 MiB ranges through the Platform's authenticated playback endpoint.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Trend } from 'k6/metrics';
import { client, expect, json, management, signIn } from './seed.js';

const video = open(__ENV.HERBERGER_VIDEO_FILE, 'b');
const chunk = 1024 * 1024;
const firstByte = new Trend('range_first_byte_ms', true);

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  setupTimeout: '2m',
  scenarios: {
    coaches: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    range_first_byte_ms: ['max<=500'],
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
