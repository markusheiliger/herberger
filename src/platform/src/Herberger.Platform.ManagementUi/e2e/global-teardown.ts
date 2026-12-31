import type { ChildProcess } from 'node:child_process';
import { once } from 'node:events';
import { rm } from 'node:fs/promises';

/** Stops the stamp started by global-setup.ts and removes its test-only secret files. */
export default async function globalTeardown(): Promise<void> {
  const state = globalThis.herbergerE2e;
  if (state === undefined) {
    return;
  }
  await Promise.all([stop(state.platform), stop(state.init)]);
  await Promise.allSettled([state.postgres.stop(), state.rustfs.stop(), state.smtp.stop()]);
  await rm(state.secrets, { recursive: true, force: true });
  globalThis.herbergerE2e = undefined;
}

async function stop(child: ChildProcess): Promise<void> {
  if (child.exitCode === null && child.signalCode === null) {
    const exited = once(child, 'exit');
    child.kill();
    await exited;
  }
}
