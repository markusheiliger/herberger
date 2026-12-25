import { api, type ApiResponse } from './client';

/** Cancels a read after five seconds, including when the response body stalls. */
export async function boundedRequest<T>(
  path: string,
  controller: AbortController,
  timeoutError: Error = new Error('The request timed out.'),
): Promise<ApiResponse<T>> {
  const { signal } = controller;
  signal.throwIfAborted();
  const timer = setTimeout(() => controller.abort(timeoutError), 5000);
  let cancel: (() => void) | undefined;
  try {
    const cancelled = new Promise<never>((_, reject) => {
      cancel = () => reject(signal.reason);
      signal.addEventListener('abort', cancel, { once: true });
    });
    return await Promise.race([api<T>(path, { signal }), cancelled]);
  } catch (error) {
    if (signal.aborted) throw signal.reason;
    throw error;
  } finally {
    clearTimeout(timer);
    if (cancel !== undefined) signal.removeEventListener('abort', cancel);
  }
}
