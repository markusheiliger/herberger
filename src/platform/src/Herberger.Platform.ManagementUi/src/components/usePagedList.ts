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

async function load<T>(path: string, cursor: string | null): Promise<Loaded<T>> {
  try {
    return { page: (await api<Page<T>>(pagePath(path, cursor))).data };
  } catch (caught) {
    return {
      error:
        caught instanceof ApiError
          ? caught
          : new ApiError({ type: 'about:blank', status: 0, title: 'The list could not be loaded. Try again.' }),
    };
  }
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean): ListState<T> {
  return 'page' in loaded
    ? {
        ...state,
        pages: append ? [...state.pages, loaded.page.items] : [loaded.page.items],
        cursor: loaded.page.nextCursor,
        loading: false,
        error: null,
        appended: append ? loaded.page.items.length : null,
      }
    : { ...state, loading: false, error: loaded.error };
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
    loadedCursors: (string | null)[];
    busy: boolean;
  } | null>(null);

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({ source, pages: [[]], cursor: null, loading: true, error: null, appended: null, refreshError: false });
  }

  useEffect(() => {
    const request = { source, cursor: null as string | null, loadedCursors: [] as (string | null)[], busy: true };
    active.current = request;
    void load<T>(path, null).then((loaded) => {
      if (active.current === request) {
        request.cursor = 'page' in loaded ? loaded.page.nextCursor : null;
        if ('page' in loaded) request.loadedCursors.push(null);
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, false) : current));
      }
    });
    return () => {
      if (active.current === request) {
        active.current = null;
      }
    };
  }, [path, source]);

  useEffect(() => {
    const request = active.current;
    if (liveKey === undefined || request === null) return;
    let stopped = false;
    let index = 0;
    let timer: ReturnType<typeof setTimeout>;
    const refresh = async () => {
      if (!request.busy && request.loadedCursors.length > 0) {
        const pageIndex = index % request.loadedCursors.length;
        const loaded = await load<T>(path, request.loadedCursors[pageIndex] ?? null);
        if (stopped || active.current !== request) return;
        index = pageIndex + 1;
        if ('page' in loaded) {
          const latest = new Map(loaded.page.items.map((item) => [liveKey(item), item]));
          // Keep the cursors of already loaded pages. A refreshed page may now overlap its neighbor.
          const nextCursor =
            request.cursor === null && !request.busy && pageIndex === request.loadedCursors.length - 1
              ? loaded.page.nextCursor
              : request.cursor;
          request.cursor = nextCursor;
          setState((current) =>
            current.source === source
              ? {
                  ...current,
                  pages: current.pages.map((items, i) =>
                    i === pageIndex ? loaded.page.items : items.map((item) => latest.get(liveKey(item)) ?? item),
                  ),
                  cursor: nextCursor,
                  refreshError: false,
                }
              : current,
          );
        } else {
          setState((current) => (current.source === source ? { ...current, refreshError: true } : current));
        }
      }
      if (!stopped) timer = setTimeout(() => void refresh(), 1500);
    };
    timer = setTimeout(() => void refresh(), 1500);
    return () => {
      stopped = true;
      clearTimeout(timer);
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
    setState((current) => ({ ...current, loading: true, error: null, appended: null }));
    void load<T>(path, cursor).then((loaded) => {
      if (active.current === request) {
        if ('page' in loaded) {
          request.cursor = loaded.page.nextCursor;
          request.loadedCursors.push(cursor);
        }
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, true) : current));
      }
    });
  }, [path, source, state.cursor]);

  const reload = useCallback(() => {
    active.current = null;
    setGeneration((g) => g + 1);
  }, []);

  const allItems = state.pages.flat();
  const seen = new Set<string>();
  const items =
    liveKey === undefined
      ? allItems
      : allItems.filter((item) => {
          const key = liveKey(item);
          if (seen.has(key)) return false;
          seen.add(key);
          return true;
        });
  return {
    items,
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
