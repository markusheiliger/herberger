import http from 'k6/http';
import { sleep } from 'k6';
import { Rate } from 'k6/metrics';
import { base, expect, inspectionAccepted, json, management, seedCoach, signIn, stageVideo } from './seed.js';

const video = open(__ENV.HERBERGER_INTAKE_FILE, 'b');
const managerCount = 10;
const staff = `${base}/api/staff/v1/manager`;
const accepted = new Rate('both_intakes_accepted');

export const options = {
  insecureSkipTLSVerify: __ENV.HERBERGER_INSECURE_TLS === 'true',
  batch: managerCount,
  batchPerHost: managerCount,
  setupTimeout: '3m',
  scenarios: {
    combined: { executor: 'shared-iterations', vus: 1, iterations: 1, maxDuration: '2m' },
  },
  thresholds: { both_intakes_accepted: ['rate==1'] },
};

export function setup() {
  const admin = signIn();
  const run = Date.now();
  const managers = Array.from({ length: managerCount }, (_, index) => {
    const { id, secret } = expect(json('POST', `${management}/staff-managers`, {
      displayName: `Performance Manager ${index + 1}`,
      contactEmail: `perf-${run}-${index + 1}@example.test`,
    }, admin.headers), 201, 'Register Staff Manager').json();
    const headers = { Authorization: `Bearer ${secret}` };
    const me = expect(http.get(`${staff}/me`, { headers }), 200, 'Authenticate Staff Manager').json();
    if (!id || me.id !== id) throw new Error('Staff API returned the wrong Manager identity.');
    return { id, headers };
  });
  if (new Set(managers.map(({ id }) => id)).size !== managerCount) {
    throw new Error(`Expected ${managerCount} distinct Staff Manager registrations.`);
  }
  const coach = seedCoach(`Memory workload ${run}`, admin);
  const uploads = [1, 2].map((index) => stageVideo(coach, `Concurrent intake ${index}`, video));
  return { auth: coach.auth, managers, uploads };
}

export default function ({ auth, managers, uploads }) {
  let completed = false;
  try {
    const videoIds = http.batch(uploads.map((url) => ({ method: 'POST', url, params: { headers: auth } })))
      .map((response) => expect(response, 202, 'Complete intake upload').json('videoId'));
    const discovery = managers.map(({ headers }) => ({
      method: 'GET', url: `${staff}/jobs/available`, params: { headers, responseType: 'none', timeout: '5s' },
    }));
    let pending = videoIds;
    let nextInspection = 0;
    const deadline = Date.now() + 90_000;
    do {
      const start = Date.now();
      const responses = http.batch(discovery);
      const end = Date.now();
      responses.forEach((response) => expect(response, 200, 'Discover jobs as Staff Manager'));
      console.log(`manager-batch ${start} ${end} ${responses.length}`);
      if (end >= nextInspection) {
        pending = pending.filter((videoId) => !inspectionAccepted(auth, videoId));
        nextInspection = end + 250;
      }
      if (pending.length === 0) {
        completed = true;
        return;
      }
      sleep(0.025);
    } while (Date.now() < deadline);
    throw new Error(`Timed out waiting for ${pending.length} video intake(s).`);
  } finally {
    accepted.add(completed);
  }
}
