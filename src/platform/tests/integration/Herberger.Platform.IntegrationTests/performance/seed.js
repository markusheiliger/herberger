import http from 'k6/http';

export const base = __ENV.HERBERGER_URL;
export const management = `${base}/api/management/v1`;
export const client = `${base}/api/client/v1`;

export function expect(response, status, step) {
  if (response.status !== status) {
    throw new Error(`${step}: expected HTTP ${status}, got ${response.status} (${response.error || 'unexpected response'}).`);
  }
  return response;
}

export function json(method, url, body, headers = {}) {
  return http.request(method, url, JSON.stringify(body), {
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

export function signIn() {
  const email = __ENV.HERBERGER_ADMIN_EMAIL;
  const password = __ENV.HERBERGER_ADMIN_PASSWORD;
  if (!base || !email || !password) {
    throw new Error('Set HERBERGER_URL, HERBERGER_ADMIN_EMAIL and HERBERGER_ADMIN_PASSWORD.');
  }
  const member = expect(json('POST', `${management}/auth/sign-in`, { email, password }), 200, 'Management sign-in').json();
  expect(http.get(`${management}/me`), 200, 'Read Management profile');
  const [token] = http.cookieJar().cookiesForURL(management)['XSRF-TOKEN'] || [];
  if (!token) throw new Error('Management profile did not issue an antiforgery token.');
  return { member, email, password, headers: { 'X-XSRF-TOKEN': token } };
}
