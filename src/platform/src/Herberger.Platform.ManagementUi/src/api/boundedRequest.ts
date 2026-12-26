import { withReadDeadline, type ApiResponse } from './client';

/** Cancels a read after five seconds, including when the response body stalls. */
export async function boundedRequest<T>(
  path: string,
  controller: AbortController,
  timeoutError: Error = new Error('The request timed out.'),
): Promise<ApiResponse<T>> {
  return withReadDeadline((read) => read<T>(path), controller, timeoutError);
}
