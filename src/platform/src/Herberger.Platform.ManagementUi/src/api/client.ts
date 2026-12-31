/** The Management API client: cookie session, antiforgery header, ETags and problem documents. */

export const apiBase = '/api/management/v1';

export interface Problem {
  type: string;
  title: string;
  status: number;
  detail?: string;
  errors?: Record<string, string[]>;
  contact?: string;
}

export class ApiError extends Error {
  readonly problem: Problem;

  constructor(problem: Problem, options?: ErrorOptions) {
    super(problem.detail ?? problem.title, options);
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

export interface ApiResponse<T> {
  data: T;
  etag: string | null;
  location: string | null;
}

export interface Page<T> {
  items: T[];
  nextCursor: string | null;
}

export interface RequestOptions {
  method?: 'GET' | 'POST' | 'PATCH' | 'PUT' | 'DELETE';
  body?: unknown;
  /** The record's version, sent as `If-Match`. */
  ifMatch?: number;
  timeoutMs?: number;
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
      return problem;
    }
  } catch {
    // Not a problem document; fall through to a generic message.
  }
  return {
    type: 'about:blank',
    title: 'Something went wrong.',
    status: response.status,
    detail: 'Something went wrong. Try again, and tell the club’s administrators if it keeps happening.',
  };
}

async function request(
  path: string,
  options: RequestOptions,
  accept: string,
): Promise<{ response: Response; text: string }> {
  const method = options.method ?? 'GET';
  const headers: Record<string, string> = { Accept: accept };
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

  let response: Response;
  let text: string;
  try {
    response = await fetch(apiBase + path, {
      method,
      headers,
      credentials: 'same-origin',
      body: options.body === undefined ? null : JSON.stringify(options.body),
      signal: AbortSignal.timeout(options.timeoutMs ?? 15_000),
    });
    if (!response.ok) {
      throw new ApiError(await readProblem(response));
    }
    text = await response.text();
  } catch (error) {
    if (error instanceof ApiError) {
      throw error;
    }
    throw new ApiError(networkProblem, { cause: error });
  }

  return { response, text };
}

export async function api<T>(path: string, options: RequestOptions = {}): Promise<ApiResponse<T>> {
  const { response, text } = await request(path, options, 'application/json');
  try {
    return {
      data: (text.length > 0 ? JSON.parse(text) : undefined) as T,
      etag: response.headers.get('ETag'),
      location: response.headers.get('Location'),
    };
  } catch (error) {
    throw new ApiError(networkProblem, { cause: error });
  }
}

export async function apiText(path: string): Promise<string> {
  return (await request(path, {}, 'text/plain')).text;
}

export function isUnconfirmed(error: unknown): boolean {
  return error instanceof ApiError && error.status === 0;
}

/** Adds `limit` and `cursor` to a list path. */
export function pagePath(path: string, cursor: string | null, limit = 50): string {
  const separator = path.includes('?') ? '&' : '?';
  const query = `limit=${limit}` + (cursor === null ? '' : `&cursor=${encodeURIComponent(cursor)}`);
  return `${path}${separator}${query}`;
}
