import { once } from 'node:events';
import { rm } from 'node:fs/promises';

/** Stops the Platform, its containers and the SMTP capture started by global-setup.ts. */
export default async function globalTeardown(): Promise<void> {
  const state = globalThis.herbergerE2e;
  if (state === undefined) {
    return;
  }
  globalThis.herbergerE2e = undefined;
  const stopPlatform = async () => {
    if (state.platform.exitCode === null && state.platform.signalCode === null) {
      const stopped = once(state.platform, 'exit');
      state.platform.kill();
      await stopped;
    }
  };
  const stopped = await Promise.allSettled([
    stopPlatform(),
    state.postgres.stop(),
    state.rustfs.stop(),
    state.smtp.stop(),
  ]);
  await rm(state.secrets, { recursive: true });
  const errors = stopped.flatMap((result) => (result.status === 'rejected' ? [result.reason] : []));
  if (errors.length > 0) {
    throw new AggregateError(errors, 'Could not stop one or more end-to-end resources.');
  }
}
