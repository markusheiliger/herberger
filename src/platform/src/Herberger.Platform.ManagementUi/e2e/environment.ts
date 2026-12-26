/** Where the end-to-end Platform runs and who is seeded; shared by the config, setup and the tests. */
export const e2ePort = Number(process.env.HERBERGER_E2E_PORT ?? 18443);
export const baseURL = process.env.HERBERGER_E2E_BASE_URL ?? `https://localhost:${e2ePort}`;

export const administrator = { email: 'admin@e2e.example.org', password: 'admin password for e2e' };
export const coach = { email: 'coach@e2e.example.org', displayName: 'Casey Coach', password: 'coach password for e2e' };
export const timingSamples = 4;
export const accountTimingLinksVariable = 'HERBERGER_E2E_ACCOUNT_TIMING_LINKS';
export const failedAnalysisLinkVariable = 'HERBERGER_E2E_FAILED_ANALYSIS_LINK';

export interface AccountTimingLinks {
  email: string;
  invitation: string;
  recovery: string;
}
