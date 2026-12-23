// SC-005 budget (research R16): a range read of an accepted video returns its first byte within 500 ms.
// Seeks are random 1 MiB ranges through the Platform's authenticated playback endpoint.
import http from 'k6/http';
import { check } from 'k6';

const base = __ENV.HERBERGER_URL;
const email = __ENV.HERBERGER_COACH_EMAIL;
const password = __ENV.HERBERGER_COACH_PASSWORD;
const videoId = __ENV.HERBERGER_VIDEO_ID;
const chunk = 1024 * 1024;

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  scenarios: {
    coaches: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    // Waiting for the first byte after the request is sent; excludes connection and body download.
    'http_req_waiting{action:range}': ['p(95)<500'],
    checks: ['rate>0.99'],
  },
};

export function setup() {
  if (!base || !email || !password || !videoId) {
    throw new Error('Set HERBERGER_URL, HERBERGER_COACH_EMAIL, HERBERGER_COACH_PASSWORD and HERBERGER_VIDEO_ID.');
  }

  const token = http.post(`${base}/api/client/v1/auth/token`, JSON.stringify({ email, password }), {
    headers: { 'Content-Type': 'application/json' },
  });
  if (token.status !== 200) {
    throw new Error(`Sign-in failed with ${token.status}.`);
  }

  const accessToken = token.json('accessToken');
  const head = http.get(`${base}/api/client/v1/videos/${videoId}/playback`, {
    headers: { Authorization: `Bearer ${accessToken}`, Range: 'bytes=0-0' },
  });
  const size = Number(String(head.headers['Content-Range'] || '').split('/')[1]);
  if (!(size > 0)) {
    throw new Error(`The video is not playable (status ${head.status}).`);
  }

  return { accessToken, size };
}

export default function ({ accessToken, size }) {
  const start = Math.floor(Math.random() * Math.max(1, size - chunk));
  const end = Math.min(size - 1, start + chunk - 1);
  const response = http.get(`${base}/api/client/v1/videos/${videoId}/playback`, {
    headers: { Authorization: `Bearer ${accessToken}`, Range: `bytes=${start}-${end}` },
    tags: { action: 'range' },
  });
  check(response, { 'partial content': (r) => r.status === 206 });
}
