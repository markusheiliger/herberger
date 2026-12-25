import { api, type ApiResponse } from './client';
import { withRequestDeadline } from './requestDeadline';

/** Cancels a read after five seconds, including when the response body stalls. */
export async function boundedRequest<T>(
  path: string,
  controller: AbortController,
  timeoutError: Error = new Error('The request timed out.'),
): Promise<ApiResponse<T>> {
  return withRequestDeadline((signal) => api<T>(path, { signal }), controller, timeoutError);
}
