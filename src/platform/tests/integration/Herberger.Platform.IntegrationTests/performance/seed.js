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

export function seedCoach(teamName, { member, email, password, headers }) {
  const { id: teamId, version } = expect(json('POST', `${management}/teams`, { name: teamName }, headers), 201, 'Create team').json();
  expect(json('PUT', `${management}/teams/${teamId}/coaches`, { memberIds: [member.id] }, {
    ...headers, 'If-Match': `"${version}"`,
  }), 200, 'Assign coach');
  const { accessToken } = expect(json('POST', `${client}/auth/token`, { email, password }), 200, 'Client sign-in').json();
  return { teamId, auth: { Authorization: `Bearer ${accessToken}` } };
}

export function stageVideo({ teamId, auth }, title, video) {
  const { id: matchId } = expect(json('POST', `${client}/teams/${teamId}/matches`, { title }, auth), 201, 'Create match').json();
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
  return `${uploads}/${uploadId}/complete`;
}

export function inspectionAccepted(auth, videoId) {
  const state = expect(http.get(`${client}/videos/${videoId}`, { headers: auth }), 200, 'Read inspection status').json();
  if (state.inspectionState === 'pending') return false;
  if (state.inspectionState === 'accepted') return true;
  throw new Error(`Video inspection ended in ${state.inspectionState}: ${state.rejectionReason || 'not accepted'}.`);
}
