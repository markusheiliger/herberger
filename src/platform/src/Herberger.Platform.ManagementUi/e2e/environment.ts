/** Where the end-to-end Platform runs and who is seeded; shared by the config, setup and the tests. */
export const e2ePort = Number(process.env.HERBERGER_E2E_PORT ?? 18443);
export const baseURL = process.env.HERBERGER_E2E_BASE_URL ?? `https://localhost:${e2ePort}`;

export const administrator = { email: 'admin@e2e.example.org', password: 'admin password for e2e' };
export const coach = { email: 'coach@e2e.example.org', displayName: 'Casey Coach', password: 'coach password for e2e' };
export const failedDeliveryRecipient = 'retry@e2e.example.org';
export const mediaFixture = { matchTitle: 'Keyboard Cup', fileName: 'keyboard-cup.mp4' };
