import http from 'k6/http';
import { check } from 'k6';
import { administrator, base, createMatch, insecureSkipTLSVerify } from './seed.js';

export const options = {
  insecureSkipTLSVerify,
  discardResponseBodies: true,
  scenarios: {
    administrators: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    'http_req_duration{action:management}': ['p(95)<=1000'],
    checks: ['rate==1'],
  },
};

const pages = [
  '/',
  '/api/management/v1/me',
  '/api/management/v1/members?limit=50',
  '/api/management/v1/teams?limit=50',
  '/api/management/v1/videos?limit=50',
  '/api/management/v1/analyses?limit=50',
  '/api/management/v1/staff-managers?limit=50',
  '/api/management/v1/email-deliveries?limit=50',
  '/api/management/v1/access-denials?limit=50',
];

export function setup() {
  const admin = administrator();
  createMatch(admin);
  return { session: admin.session };
}

export default function ({ session }) {
  for (const path of pages) {
    const response = http.get(`${base}${path}`, {
      cookies: { '__Host-herberger': session },
      tags: { action: 'management' },
    });
    check(response, { [`${path} succeeds`]: (r) => r.status === 200 });
  }
}
