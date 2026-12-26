/** Bounds the entire request, including reading its response body. */
export async function withRequestDeadline<T>(
  work: (signal: AbortSignal) => Promise<T>,
  controller: AbortController,
  timeoutError: Error | (() => Error),
): Promise<T> {
  const { signal } = controller;
  signal.throwIfAborted();
  const timer = setTimeout(
    () => controller.abort(typeof timeoutError === 'function' ? timeoutError() : timeoutError),
    5000,
  );
  let cancel: (() => void) | undefined;
  try {
    const cancelled = new Promise<never>((_, reject) => {
      cancel = () => reject(signal.reason);
      signal.addEventListener('abort', cancel, { once: true });
    });
    return await Promise.race([work(signal), cancelled]);
  } catch (error) {
    if (signal.aborted) throw signal.reason;
    throw error;
  } finally {
    clearTimeout(timer);
    if (cancel !== undefined) signal.removeEventListener('abort', cancel);
  }
}
