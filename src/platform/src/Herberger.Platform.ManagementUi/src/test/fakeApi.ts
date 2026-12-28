import { vi } from 'vitest';

export interface FakeRoute {
  method?: string;
  path: string | RegExp;
  status?: number;
  body?: unknown;
  reply?: (call: Call) => unknown;
  /** Waits for this promise before answering, to observe the pending state. */
  delay?: Promise<void>;
}

export interface Call {
  method: string;
  path: string;
  headers: Record<string, string>;
  body: unknown;
}

/** Replaces fetch with answers for the given routes; later routes win. Returns the recorded calls. */
export function fakeApi(routes: FakeRoute[]): Call[] {
  const calls: Call[] = [];
  vi.stubGlobal(
    'fetch',
    vi.fn(async (input: string, init: RequestInit = {}) => {
      const method = init.method ?? 'GET';
      const path = input.replace('/api/management/v1', '');
      const body = typeof init.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined;
      const call = { method, path, headers: (init.headers ?? {}) as Record<string, string>, body };
      calls.push(call);
      const route = [...routes]
        .reverse()
        .find(
          (r) =>
            (r.method ?? 'GET') === method &&
            (typeof r.path === 'string' ? path.split('?')[0] === r.path : r.path.test(path)),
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
      const responseBody = route.reply === undefined ? route.body : route.reply(call);
      return new Response(responseBody === undefined ? null : JSON.stringify(responseBody), {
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

export function deferred() {
  let resolve = () => {};
  const promise = new Promise<void>((done) => {
    resolve = done;
  });
  return { promise, resolve };
}
