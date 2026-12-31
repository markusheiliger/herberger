/** Where the end-to-end Platform runs and who is seeded; shared by the config, setup and the tests. */
export const e2ePort = Number(process.env.HERBERGER_E2E_PORT ?? 18443);
export const baseURL = process.env.HERBERGER_E2E_BASE_URL ?? `https://localhost:${e2ePort}`;

export const administrator = { email: 'admin@e2e.example.org', password: 'admin password for e2e' };
export const coach = { email: 'coach@e2e.example.org', displayName: 'Casey Coach', password: 'coach password for e2e' };
export const keyboardMember = { email: 'keyboard-account@e2e.example.org', displayName: 'Keyboard Member' };
export const timingMember = { email: 'timing-account@e2e.example.org', displayName: 'Timing Account' };
export const auditDenialPath = '/api/management/v1/access-denials';
export const fixtureTime = '2026-12-21T09:00:00Z';
export const fixtureVideo = 'training.mp4';
export const fixtureJob = '00000000-0000-4000-8000-000000000006';
export const fixtureRenderJob = '00000000-0000-4000-8000-000000000007';
export const fixtureDelivery = 'failed@e2e.example.org';
export const competingDelivery = 'competing-failed@e2e.example.org';
export const settlementRenderJob = '00000000-0000-4000-8000-000000000037';
export const resultsVideo = 'results-cleanup.mp4';
export const resultsJob = '00000000-0000-4000-8000-000000000046';
export const deletionVideo = 'video-cleanup.mp4';
export const timingVideo = 'timing.mp4';
export const timingJob = '00000000-0000-4000-8000-000000000016';
export const timingRenderJob = '00000000-0000-4000-8000-000000000017';
export const timingDelivery = 'timing-failed@e2e.example.org';
