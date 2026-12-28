import http from 'k6/http';
import { check } from 'k6';
import { base, bearer, client, insecureSkipTLSVerify, seedPlayback } from './seed.js';

const fixture = open(__ENV.HERBERGER_VIDEO_FILE, 'b');
const chunk = 1024 * 1024;

export const options = {
  insecureSkipTLSVerify,
  discardResponseBodies: true,
  scenarios: {
    coaches: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    'http_req_waiting{action:range}': ['max<=500'],
    checks: ['rate==1'],
  },
};

export function setup() {
  const { accessToken, videoId } = seedPlayback(fixture);
  const path = `${base}${client}/videos/${videoId}/playback`;
  const response = http.head(path, { headers: bearer(accessToken) });
  const size = Number(response.headers['Content-Length']);
  if (response.status !== 200 || !Number.isSafeInteger(size) || size < 2) {
    throw new Error(`The seeded video has no usable playback length (HTTP ${response.status}).`);
  }
  return { accessToken, path, size };
}

export default function ({ accessToken, path, size }) {
  const length = Math.min(chunk, Math.floor(size / 2));
  const start = Math.floor(Math.random() * (size - length + 1));
  const end = start + length - 1;
  const response = http.get(path, {
    headers: { ...bearer(accessToken), Range: `bytes=${start}-${end}` },
    tags: { action: 'range' },
  });
  check(response, {
    'requested partial content': (r) => r.status === 206 && r.headers['Content-Range'] === `bytes ${start}-${end}/${size}`,
  });
}
