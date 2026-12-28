/** Stops the Platform, its containers and the SMTP capture started by global-setup.ts. */
export default async function globalTeardown(): Promise<void> {
  const state = globalThis.herbergerE2e;
  if (state === undefined) {
    return;
  }
  if (state.platform.exitCode === null && state.platform.signalCode === null) {
    const exited = once(state.platform, 'exit');
    state.platform.kill();
    await exited;
  }
  await Promise.all([state.postgres.stop(), state.rustfs.stop(), state.smtp.stop()]);
  rmSync(state.secrets, { recursive: true });
  globalThis.herbergerE2e = undefined;
}
import { once } from 'node:events';
import { rmSync } from 'node:fs';
