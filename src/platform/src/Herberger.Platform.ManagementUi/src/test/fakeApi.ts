import { vi } from 'vitest';

export interface FakeRoute {
  method?: string;
  path: string | RegExp;
  status?: number;
  body?: unknown;
  /** Waits for this promise before answering, to observe the pending state. */
  delay?: Promise<void>;
  /** Answers with headers immediately, but waits for this promise before sending the body. */
  bodyDelay?: Promise<void>;
  failure?: 'transport' | 'body';
}

export interface Call {
  method: string;
  path: string;
  headers: Record<string, string>;
  body: unknown;
}

export function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}

/**
 * Replaces fetch with answers for the given routes; later routes win. Returns the recorded calls.
 * String paths without a query match any query; string paths with one must match exactly.
 */
export function fakeApi(routes: FakeRoute[]): Call[] {
  const calls: Call[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: string, init: RequestInit = {}) => {
      const method = init.method ?? 'GET';
      const path = input.replace('/api/management/v1', '');
      const body = typeof init.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined;
      calls.push({ method, path, headers: (init.headers ?? {}) as Record<string, string>, body });
      const route = [...routes]
        .reverse()
        .find(
          (r) =>
            (r.method ?? 'GET') === method &&
            (typeof r.path === 'string'
              ? (r.path.includes('?') ? path : path.split('?')[0]) === r.path
              : r.path.test(path)),
        );
      if (route === undefined) {
        return new Response(
          JSON.stringify({ title: 'Not found', status: 404, detail: `No fake for ${method} ${path}` }),
          { status: 404 },
        );
      }
      if (route.delay !== undefined) {
        await route.delay;
      }
      const status = route.status ?? 200;
      if (route.failure === 'transport') throw new TypeError('Connection lost');
      if (route.failure === 'body') {
        return new Response(
          new ReadableStream({
            start(controller) {
              controller.error(new TypeError('Response body lost'));
            },
          }),
          { status },
        );
      }
      if (route.bodyDelay !== undefined) {
        return new Response(
          new ReadableStream({
            async pull(controller) {
              await route.bodyDelay;
              controller.enqueue(new TextEncoder().encode(JSON.stringify(route.body)));
              controller.close();
            },
          }),
          { status },
        );
      }
      return new Response(route.body === undefined ? null : JSON.stringify(route.body), {
        status,
        headers: { 'Content-Type': status >= 400 ? 'application/problem+json' : 'application/json' },
      });
    }),
  );
  return calls;
}

export const administrator = {
  id: '00000000-0000-0000-0000-000000000001',
  email: 'ada@example.org',
  displayName: 'Ada Admin',
  isAdministrator: true,
  notificationEmailsEnabled: true,
};

export function page<T>(items: T[], nextCursor: string | null = null) {
  return { items, nextCursor };
}

export const unexpectedProblem = {
  type: 'https://herberger.app/problems/unexpected',
  title: 'Something went wrong.',
  detail: "Try again. If it keeps happening, tell the club's administrators and include the trace ID.",
  detailIsAction: true,
  traceId: 'internal-diagnostic-id',
};

export const unexpectedMessage =
  'Something went wrong. Try again. If it keeps happening, tell the club’s administrators.';

export const unsupportedMediaProblem = {
  type: 'https://herberger.app/problems/unsupported-media-type',
  title: 'This request content type is not supported.',
  detail: 'Send a JSON request body with Content-Type: application/json and try again.',
  detailIsAction: true,
};

export const unsupportedMediaMessage = `${unsupportedMediaProblem.title} ${unsupportedMediaProblem.detail}`;
