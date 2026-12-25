import { useCallback, useEffect, useRef, useState } from 'react';
import { api, ApiError, pagePath, type Page } from '../api/client';

export interface PagedList<T> {
  items: T[];
  loading: boolean;
  error: ApiError | null;
  refreshError?: boolean;
  hasMore: boolean;
  appended: number | null;
  loadMore: () => void;
  reload: () => void;
  replace: (item: T, key: (item: T) => string) => void;
  prepend: (item: T) => void;
  remove: (predicate: (item: T) => boolean) => void;
}

interface ListState<T> {
  source: string;
  pages: T[][];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
  appended: number | null;
  refreshError: boolean;
}

type Loaded<T> = { page: Page<T> } | { error: ApiError };

interface Refresh<T> {
  pages: T[][];
  cursor: string | null;
  controller: AbortController;
}

async function load<T>(path: string, cursor: string | null, controller: AbortController): Promise<Loaded<T>> {
  const timedOut = new ApiError({ type: 'about:blank', status: 0, title: 'Loading the list timed out. Try again.' });
  const timer = setTimeout(() => controller.abort(timedOut), 5000);
  const { signal } = controller;
  let cancel: (() => void) | undefined;
  try {
    const cancelled = new Promise<never>((_, reject) => {
      cancel = () => reject(signal.reason);
      signal.addEventListener('abort', cancel, { once: true });
    });
    const result = await Promise.race([api<Page<T>>(pagePath(path, cursor), { signal }), cancelled]);
    return { page: result.data };
  } catch (caught) {
    return {
      error:
        signal.reason === timedOut
          ? timedOut
          : caught instanceof ApiError
            ? caught
            : new ApiError({ type: 'about:blank', status: 0, title: 'The list could not be loaded. Try again.' }),
    };
  } finally {
    clearTimeout(timer);
    if (cancel !== undefined) signal.removeEventListener('abort', cancel);
  }
}

function unique<T>(items: T[], key?: (item: T) => string, seen = new Set<string>()): T[] {
  return key === undefined
    ? items
    : items.filter((item) => {
        const id = key(item);
        if (seen.has(id)) return false;
        seen.add(id);
        return true;
      });
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean, key?: (item: T) => string): ListState<T> {
  if ('error' in loaded) return { ...state, loading: false, error: loaded.error };
  const seen = append && key !== undefined ? new Set(state.pages.flat().map(key)) : undefined;
  const items = unique(loaded.page.items, key, seen);
  return {
    ...state,
    pages: append ? [...state.pages, items] : [items],
    cursor: loaded.page.nextCursor,
    loading: false,
    error: null,
    appended: append ? items.length : null,
  };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(path: string, liveKey?: (item: T) => string): PagedList<T> {
  const [generation, setGeneration] = useState(0);
  const source = `${path}#${generation}`;
  const [state, setState] = useState<ListState<T>>({
    source,
    pages: [[]],
    cursor: null,
    loading: true,
    error: null,
    appended: null,
    refreshError: false,
  });
  const active = useRef<{
    source: string;
    cursor: string | null;
    depth: number;
    busy: boolean;
    foreground: AbortController;
    refresh: Refresh<T> | null;
  } | null>(null);

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({ source, pages: [[]], cursor: null, loading: true, error: null, appended: null, refreshError: false });
  }

  useEffect(() => {
    const request = {
      source,
      cursor: null as string | null,
      depth: 0,
      busy: true,
      foreground: new AbortController(),
      refresh: null as Refresh<T> | null,
    };
    active.current = request;
    void load<T>(path, null, request.foreground).then((loaded) => {
      if (active.current === request) {
        request.cursor = 'page' in loaded ? loaded.page.nextCursor : null;
        if ('page' in loaded) request.depth = 1;
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, false) : current));
      }
    });
    return () => {
      if (active.current === request) {
        active.current = null;
      }
      request.foreground.abort();
    };
  }, [path, source]);

  useEffect(() => {
    const request = active.current;
    if (liveKey === undefined || request === null) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    const refresh = async () => {
      if (!request.busy && request.depth > 0) {
        // Walk fresh cursors from the head, one request per tick, and publish the prefix together.
        const draft = (request.refresh ??= { pages: [], cursor: null, controller: new AbortController() });
        const loaded = await load<T>(path, draft.cursor, draft.controller);
        if (stopped || active.current !== request) return;
        if (request.refresh === draft) {
          if ('page' in loaded) {
            draft.pages.push(loaded.page.items);
            draft.cursor = loaded.page.nextCursor;
            if (draft.cursor === null || draft.pages.length === request.depth) {
              request.refresh = null;
              const cursor = draft.cursor;
              request.cursor = cursor;
              const seen = new Set<string>();
              const pages = draft.pages.map((items) => unique(items, liveKey, seen));
              setState((current) =>
                current.source === source
                  ? {
                      ...current,
                      pages,
                      cursor,
                      error: cursor === null ? null : current.error,
                      appended: null,
                      refreshError: false,
                    }
                  : current,
              );
            }
          } else {
            request.refresh = null;
            setState((current) => (current.source === source ? { ...current, refreshError: true } : current));
          }
        }
      }
      if (!stopped) timer = setTimeout(() => void refresh(), 1500);
    };
    timer = setTimeout(() => void refresh(), 1500);
    return () => {
      stopped = true;
      clearTimeout(timer);
      request.refresh?.controller.abort();
      request.refresh = null;
    };
  }, [liveKey, path, source]);

  const loadMore = useCallback(() => {
    const request = active.current;
    if (
      request === null ||
      request.source !== source ||
      request.busy ||
      request.cursor === null ||
      request.cursor !== state.cursor
    ) {
      return;
    }
    const cursor = request.cursor;
    request.busy = true;
    request.foreground = new AbortController();
    request.refresh?.controller.abort();
    request.refresh = null;
    setState((current) => ({ ...current, loading: true, error: null, appended: null }));
    void load<T>(path, cursor, request.foreground).then((loaded) => {
      if (active.current === request) {
        if ('page' in loaded) {
          request.cursor = loaded.page.nextCursor;
          request.depth++;
        }
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, true, liveKey) : current));
      }
    });
  }, [liveKey, path, source, state.cursor]);

  const reload = useCallback(() => {
    active.current = null;
    setGeneration((g) => g + 1);
  }, []);

  return {
    items: unique(state.pages.flat(), liveKey),
    loading: state.loading,
    error: state.error,
    refreshError: state.refreshError,
    hasMore: state.cursor !== null,
    appended: state.appended,
    loadMore,
    reload,
    replace: (item, key) =>
      setState((current) => ({
        ...current,
        pages: current.pages.map((items) => items.map((existing) => (key(existing) === key(item) ? item : existing))),
      })),
    prepend: (item) =>
      setState((current) => ({ ...current, pages: [[item, ...(current.pages[0] ?? [])], ...current.pages.slice(1)] })),
    remove: (predicate) =>
      setState((current) => ({
        ...current,
        pages: current.pages.map((items) => items.filter((item) => !predicate(item))),
      })),
  };
}
