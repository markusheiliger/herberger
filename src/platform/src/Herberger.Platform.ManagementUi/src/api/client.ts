/** The Management API client: cookie session, antiforgery header, ETags and problem documents. */
import { withRequestDeadline } from './requestDeadline';

export const apiBase = '/api/management/v1';

export interface Problem {
  type: string;
  title: string;
  status: number;
  detail?: string;
  detailIsAction?: boolean;
  errors?: Record<string, string[]>;
  contact?: string;
}

export class ApiError extends Error {
  readonly problem: Problem;

  constructor(problem: Problem) {
    super(problemMessage(problem));
    this.name = 'ApiError';
    this.problem = problem;
  }

  get status(): number {
    return this.problem.status;
  }

  /** The message for one form field, if the server reported one. */
  fieldError(field: string): string | undefined {
    return this.problem.errors?.[field]?.[0];
  }
}

function problemMessage({ title, detail, detailIsAction, type }: Problem): string {
  if (!detail) return title;
  if (detailIsAction !== true) return detail;
  // Management does not display the trace ID from the diagnostic problem extension.
  const action =
    type === 'https://herberger.app/problems/unexpected'
      ? 'Try again. If it keeps happening, tell the club’s administrators.'
      : detail;
  return action.startsWith(title) ? action : `${title} ${action}`;
}

export function isAccessDenial(error: unknown): error is ApiError & { readonly status: 401 | 403 } {
  return error instanceof ApiError && (error.status === 401 || error.status === 403);
}

/** Unsafe requests also return 403 if the antiforgery token could not be verified. */
export function isMutationAccessDenial(error: unknown): error is ApiError {
  return (
    isAccessDenial(error) &&
    (error.status !== 403 ||
      error.problem.detail !== 'The request could not be verified. Reload the page and try again.')
  );
}

export class UnconfirmedMutation extends ApiError {
  constructor(detail = 'The Platform did not confirm the change. Check the current state before trying again.') {
    super({
      type: 'about:blank',
      title: 'The Platform did not confirm the change.',
      status: 0,
      detail,
    });
    this.name = 'UnconfirmedMutation';
  }
}

export interface ApiResponse<T> {
  data: T;
  etag: string | null;
}

export type ManagementRead = <T>(path: string) => Promise<ApiResponse<T>>;

export interface Page<T> {
  items: T[];
  nextCursor: string | null;
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PATCH' | 'PUT' | 'DELETE';
  body?: unknown;
  signal?: AbortSignal;
  /** The record's version, sent as `If-Match`. */
  ifMatch?: number;
}

export function readCookie(name: string): string | undefined {
  const prefix = `${name}=`;
  const match = document.cookie.split('; ').find((part) => part.startsWith(prefix));
  return match === undefined ? undefined : decodeURIComponent(match.slice(prefix.length));
}

const networkProblem: Problem = {
  type: 'about:blank',
  title: 'The Platform could not be reached.',
  status: 0,
  detail: 'The Platform could not be reached. Check your connection and try again.',
};

async function readProblem(response: Response): Promise<Problem> {
  try {
    const problem = (await response.json()) as Problem;
    if (typeof problem.title === 'string') {
      return { ...problem, status: response.status };
    }
  } catch {
    // Not a problem document; fall through to a generic message.
  }
  return rejectionProblem(response.status);
}

function rejectionProblem(status: number): Problem {
  return {
    type: 'about:blank',
    title: 'Something went wrong.',
    status,
    detail: 'Something went wrong. Try again, and tell the club’s administrators if it keeps happening.',
  };
}

export async function api<T>(path: string, options: RequestOptions = {}): Promise<ApiResponse<T>> {
  if (options.method === undefined || options.method === 'GET') return send<T>(path, options);
  let rejectionStatus: number | undefined;
  try {
    return await withRequestDeadline(
      (deadline) =>
        send<T>(
          path,
          { ...options, signal: options.signal ? AbortSignal.any([options.signal, deadline]) : deadline },
          (status) => (rejectionStatus = status),
        ),
      new AbortController(),
      new UnconfirmedMutation(),
    );
  } catch (error) {
    // A definitive rejection still counts if its problem document never finishes arriving.
    if (error instanceof UnconfirmedMutation && rejectionStatus !== undefined) {
      throw new ApiError(rejectionProblem(rejectionStatus));
    }
    throw error;
  }
}

export function withReadDeadline<T>(
  work: (read: ManagementRead) => Promise<T>,
  controller: AbortController,
  timeoutError: Error,
  lifetime?: AbortSignal,
): Promise<T> {
  let denialStatus: number | undefined;
  return withRequestDeadline(
    (deadline) => {
      const signal = lifetime === undefined ? deadline : AbortSignal.any([deadline, lifetime]);
      return work(<T>(path: string) => {
        signal.throwIfAborted();
        return send<T>(path, { signal }, (status) => {
          if (status === 401 || status === 403) denialStatus = status;
        });
      });
    },
    controller,
    // The headers already established denial even if the problem document stalled.
    () => (denialStatus === undefined ? timeoutError : new ApiError(rejectionProblem(denialStatus))),
  );
}

async function send<T>(
  path: string,
  options: RequestOptions,
  onRejected?: (status: number) => void,
): Promise<ApiResponse<T>> {
  const method = options.method ?? 'GET';
  const headers: Record<string, string> = { Accept: 'application/json' };
  if (options.body !== undefined) {
    headers['Content-Type'] = 'application/json';
  }
  if (method !== 'GET') {
    const token = readCookie('XSRF-TOKEN');
    if (token !== undefined) {
      headers['X-XSRF-TOKEN'] = token;
    }
  }
  if (options.ifMatch !== undefined) {
    headers['If-Match'] = `"${options.ifMatch}"`;
  }

  const body = options.body === undefined ? null : JSON.stringify(options.body);
  let response: Response;
  try {
    response = await fetch(apiBase + path, {
      method,
      headers,
      credentials: 'same-origin',
      body,
      signal: options.signal ?? null,
    });
  } catch {
    throw method === 'GET' ? new ApiError(networkProblem) : new UnconfirmedMutation();
  }

  if (!response.ok) {
    // The upstream may have committed before the gateway lost its response.
    if (method !== 'GET' && (response.status === 502 || response.status === 504)) {
      throw new UnconfirmedMutation();
    }
    onRejected?.(response.status);
    throw new ApiError(await readProblem(response));
  }

  try {
    const text = await response.text();
    return { data: (text.length > 0 ? JSON.parse(text) : undefined) as T, etag: response.headers.get('ETag') };
  } catch (error) {
    if (method !== 'GET') throw new UnconfirmedMutation();
    throw error;
  }
}

/** Adds `limit` and `cursor` to a list path. */
export function pagePath(path: string, cursor: string | null, limit = 50): string {
  const separator = path.includes('?') ? '&' : '?';
  const query = `limit=${limit}` + (cursor === null ? '' : `&cursor=${encodeURIComponent(cursor)}`);
  return `${path}${separator}${query}`;
}
