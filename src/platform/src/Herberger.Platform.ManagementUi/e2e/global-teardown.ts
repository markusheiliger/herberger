/** Stops the Platform, its containers and the SMTP capture started by global-setup.ts. */
export default async function globalTeardown(): Promise<void> {
  const state = globalThis.herbergerE2e;
  if (state === undefined) {
    return;
  }
  state.platform.kill();
  await Promise.allSettled([state.postgres.stop(), state.rustfs.stop(), state.smtp.stop()]);
  globalThis.herbergerE2e = undefined;
}
