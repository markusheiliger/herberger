import http from 'k6/http';
import { sleep } from 'k6';

export const base = __ENV.HERBERGER_URL;
export const management = '/api/management/v1';
export const client = '/api/client/v1';
export const insecureSkipTLSVerify = __ENV.HERBERGER_INSECURE_TLS === 'true';

export function request(method, path, status, body = null, headers = {}, jar) {
  const response = http.request(method, `${base}${path}`, body === null ? null : JSON.stringify(body), {
    headers: { 'Content-Type': 'application/json', ...headers },
    jar,
    responseType: 'text',
  });
  if (response.status !== status) {
    throw new Error(`${method} ${path}: expected ${status}, got ${response.status}.`);
  }
  return response;
}

export function administrator() {
  const email = __ENV.HERBERGER_ADMIN_EMAIL;
  const password = __ENV.HERBERGER_ADMIN_PASSWORD;
  if (!base || !email || !password) {
    throw new Error('Set HERBERGER_URL, HERBERGER_ADMIN_EMAIL and HERBERGER_ADMIN_PASSWORD.');
  }
  const jar = new http.CookieJar();
  const member = request('POST', `${management}/auth/sign-in`, 200, { email, password }, {}, jar).json();
  request('GET', `${management}/me`, 200, null, {}, jar);
  const cookies = jar.cookiesForURL(base);
  return {
    id: member.id,
    jar,
    session: cookies['__Host-herberger'][0],
    headers: { 'X-XSRF-TOKEN': cookies['XSRF-TOKEN'][0] },
    credentials: { email, password },
  };
}

export function bearer(token) {
  return { Authorization: `Bearer ${token}` };
}

export function createMatch(admin) {
  const name = `Performance ${Date.now()}-${Math.floor(Math.random() * 1e6)}`;
  const team = request('POST', `${management}/teams`, 201, { name }, admin.headers, admin.jar);
  const teamId = team.json('id');
  request('PUT', `${management}/teams/${teamId}/coaches`, 200, { memberIds: [admin.id] },
    { ...admin.headers, 'If-Match': team.headers.Etag }, admin.jar);
  const accessToken = request('POST', `${client}/auth/token`, 200, admin.credentials).json('accessToken');
  const match = request('POST', `${client}/teams/${teamId}/matches`, 201, { title: name }, bearer(accessToken));
  return { accessToken, matchId: match.json('id') };
}

export function prepareUpload({ accessToken, matchId }, fixture) {
  const root = `${client}/matches/${matchId}/videos/uploads`;
  const headers = bearer(accessToken);
  const upload = request('POST', root, 201, {
    fileName: 'performance.mp4', sizeBytes: fixture.byteLength, contentType: 'video/mp4',
  }, headers).json();
  const path = `${root}/${upload.uploadId}`;
  for (let offset = 0, part = 1; offset < fixture.byteLength; offset += upload.partSizeBytes, part++) {
    const response = http.put(`${base}${path}/parts/${part}`, fixture.slice(offset, offset + upload.partSizeBytes), {
      headers: { ...headers, 'Content-Type': 'application/octet-stream' },
      responseType: 'none',
    });
    if (response.status !== 204) {
      throw new Error(`Uploading video part ${part} failed with HTTP ${response.status}.`);
    }
  }
  return `${path}/complete`;
}

export function videoStatus(accessToken, videoId) {
  return request('GET', `${client}/videos/${videoId}`, 200, null, bearer(accessToken)).json('inspectionState');
}

export function seedPlayback(fixture) {
  const match = createMatch(administrator());
  const { accessToken } = match;
  const path = prepareUpload(match, fixture);
  const videoId = request('POST', path, 202, null, bearer(accessToken)).json('videoId');
  const deadline = Date.now() + 60000;
  while (Date.now() < deadline) {
    const state = videoStatus(accessToken, videoId);
    if (state === 'accepted') return { accessToken, videoId };
    if (state === 'rejected') throw new Error('The playback fixture was rejected.');
    sleep(0.25);
  }
  throw new Error('The playback fixture was not accepted within 60 seconds.');
}
