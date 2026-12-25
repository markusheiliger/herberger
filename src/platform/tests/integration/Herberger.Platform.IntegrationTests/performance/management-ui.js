// Server-side read budget; Playwright measures the full UI actions separately.
import http from 'k6/http';
import { check } from 'k6';
import { expect, json, management, signIn } from './seed.js';

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  noCookiesReset: true,
  scenarios: {
    administrators: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    'http_req_duration{action:management}': ['p(95)<=1000'],
    checks: ['rate==1'],
  },
};

const pages = [
  '/me',
  '/members?limit=50',
  '/teams?limit=50',
  '/videos?limit=50',
  '/analyses?limit=50',
  '/staff-managers?limit=50',
  '/email-deliveries?limit=50',
  '/access-denials?limit=50',
];

export function setup() {
  const { headers } = signIn();
  expect(json('POST', `${management}/teams`, { name: `Management load ${Date.now()}` }, headers), 201, 'Seed Management team');
}

export default function () {
  if (__ITER === 0) signIn();
  for (const path of pages) {
    const response = http.get(`${management}${path}`, { tags: { action: 'management' } });
    check(response, { [`${path} succeeds`]: (r) => r.status === 200 });
  }
}
