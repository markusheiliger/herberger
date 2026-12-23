// Management HTTP baseline (research R16). The browser harness measures SC-006 on actual UI writes.
// Each iteration signs in and loads the Web UI and the data behind its pages.
import http from 'k6/http';
import { check, group } from 'k6';

const base = __ENV.HERBERGER_URL;
const email = __ENV.HERBERGER_ADMIN_EMAIL;
const password = __ENV.HERBERGER_ADMIN_PASSWORD;

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  scenarios: {
    administrators: { executor: 'constant-vus', vus: Number(__ENV.VUS || 5), duration: __ENV.DURATION || '2m' },
  },
  thresholds: {
    'http_req_duration{action:management}': ['p(95)<1000'],
    checks: ['rate>0.99'],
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
  if (!base || !email || !password) {
    throw new Error('Set HERBERGER_URL, HERBERGER_ADMIN_EMAIL and HERBERGER_ADMIN_PASSWORD.');
  }
}

export default function () {
  const jar = http.cookieJar();
  const signIn = http.post(`${base}/api/management/v1/auth/sign-in`, JSON.stringify({ email, password }), {
    headers: { 'Content-Type': 'application/json' },
    tags: { action: 'management' },
  });
  check(signIn, { 'signed in': (r) => r.status === 200 });

  group('pages', () => {
    for (const path of pages) {
      const response = http.get(`${base}${path}`, { jar, tags: { action: 'management' } });
      check(response, { [`${path} succeeds`]: (r) => r.status === 200 });
    }
  });
}
