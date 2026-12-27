import { useCallback, useEffect, useRef, useState } from 'react';
import { boundedRequest } from '../api/boundedRequest';
import { ApiError, isAccessDenial, pagePath, type Page } from '../api/client';

type FilterResult = 'loaded' | 'empty';
type FirstPageRetry = 'pending' | 'loaded' | 'empty' | null;

export interface PagedList<T> {
  items: T[];
  loading: boolean;
  error: ApiError | null;
  refreshError?: boolean;
  accessDenied?: boolean;
  hasMore: boolean;
  appended: number | null;
  firstPageRetry: FirstPageRetry;
  filterResult?: FilterResult | null;
  loadMore: () => void;
  reload: () => void;
  retryFirstPage: () => void;
  replace: (item: T, key: (item: T) => string) => void;
  prepend: (item: T) => void;
  remove: (predicate: (item: T) => boolean) => void;
}

interface ListState<T> {
  source: string;
  path: string;
  pages: T[][];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
  appended: number | null;
  refreshError: boolean;
  firstPageRetry: FirstPageRetry;
  filterResult: FilterResult | 'pending' | null;
}

type Loaded<T> = { page: Page<T> } | { error: ApiError };

interface Refresh<T> {
  pages: T[][];
  cursor: string | null;
  controller: AbortController;
}

interface PagedListOptions<T> {
  key?: (item: T) => string;
  live?: boolean;
  announceFilterChanges?: boolean;
  onAccessDenied?: (error: ApiError) => void;
}

async function load<T>(path: string, cursor: string | null, controller: AbortController): Promise<Loaded<T>> {
  const timedOut = new ApiError({ type: 'about:blank', status: 0, title: 'Loading the list timed out. Try again.' });
  try {
    const result = await boundedRequest<Page<T>>(pagePath(path, cursor), controller, timedOut);
    return { page: result.data };
  } catch (caught) {
    return {
      error:
        caught instanceof ApiError
          ? caught
          : new ApiError({ type: 'about:blank', status: 0, title: 'The list could not be loaded. Try again.' }),
    };
  }
}

function unique<T>(items: T[], key: (item: T) => string, seen: Set<string>): T[] {
  return items.filter((item) => {
    const id = key(item);
    if (seen.has(id)) return false;
    seen.add(id);
    return true;
  });
}

function denied<T>(state: ListState<T>, error: ApiError): ListState<T> {
  return { ...initialList<T>(state.source, state.path), loading: false, error };
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean, key?: (item: T) => string): ListState<T> {
  if ('error' in loaded) {
    return isAccessDenial(loaded.error)
      ? denied(state, loaded.error)
      : { ...state, loading: false, error: loaded.error, firstPageRetry: null, filterResult: null };
  }
  let pages = append ? state.pages : [];
  let items = loaded.page.items;
  if (key !== undefined) {
    const incoming = new Map(items.map((item) => [key(item), item]));
    // Keep the existing row in place, but take its data from the authoritative page.
    pages = state.pages.map((page) =>
      page.map((item) => {
        const id = key(item);
        const latest = incoming.get(id);
        incoming.delete(id);
        return latest ?? item;
      }),
    );
    items = [...incoming.values()];
  }
  return {
    ...state,
    pages: append ? [...pages, items] : [[...(pages[0] ?? []), ...items]],
    cursor: loaded.page.nextCursor,
    loading: false,
    error: null,
    appended: append ? items.length : null,
    firstPageRetry:
      !append && state.firstPageRetry === 'pending'
        ? loaded.page.items.length > 0 || loaded.page.nextCursor !== null
          ? 'loaded'
          : 'empty'
        : null,
    // Snapshot the explicit filter result so background refreshes do not change its announcement.
    filterResult:
      !append && state.filterResult === 'pending'
        ? items.length > 0 || loaded.page.nextCursor !== null
          ? 'loaded'
          : 'empty'
        : null,
  };
}

function initialList<T>(source: string, path: string, firstPageRetry = false): ListState<T> {
  return {
    source,
    path,
    pages: [[]],
    cursor: null,
    loading: true,
    error: null,
    appended: null,
    refreshError: false,
    firstPageRetry: firstPageRetry ? 'pending' : null,
    filterResult: null,
  };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(
  path: string,
  { key, live = false, announceFilterChanges = false, onAccessDenied }: PagedListOptions<T> = {},
): PagedList<T> & { isDenied: () => boolean } {
  const [generation, setGeneration] = useState({ id: 0, retry: false });
  const source = `${path}#${generation.id}`;
  const [state, setState] = useState(() => initialList<T>(source, path));
  const active = useRef<{
    source: string;
    cursor: string | null;
    depth: number;
    busy: boolean;
    denied: boolean;
    foreground: AbortController;
    refresh: Refresh<T> | null;
  } | null>(null);

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({
      ...initialList<T>(source, path, state.path === path && generation.retry),
      filterResult:
        (announceFilterChanges && state.path !== path) || state.filterResult === 'pending' ? 'pending' : null,
    });
  }

  useEffect(() => {
    const request = {
      source,
      cursor: null as string | null,
      depth: 0,
      busy: true,
      denied: false,
      foreground: new AbortController(),
      refresh: null as Refresh<T> | null,
    };
    active.current = request;
    void load<T>(path, null, request.foreground).then((loaded) => {
      if (active.current === request) {
        request.cursor = 'page' in loaded ? loaded.page.nextCursor : null;
        if ('page' in loaded) request.depth = 1;
        else if (isAccessDenial(loaded.error)) {
          request.denied = true;
          onAccessDenied?.(loaded.error);
        }
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, false, key) : current));
      }
    });
    return () => {
      if (active.current === request) {
        active.current = null;
      }
      request.foreground.abort();
    };
  }, [key, live, onAccessDenied, path, source]);

  useEffect(() => {
    const request = active.current;
    if (!live || key === undefined || request === null) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    const refresh = async () => {
      if (!request.busy && request.depth === 0) return;
      if (!request.busy) {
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
              const pages = draft.pages.map((items) => unique(items, key, seen));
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
            if (isAccessDenial(loaded.error)) {
              request.denied = true;
              request.cursor = null;
              request.depth = 0;
              const { error } = loaded;
              onAccessDenied?.(error);
              setState((current) => (current.source === source ? denied(current, error) : current));
              return;
            }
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
  }, [key, live, onAccessDenied, path, source]);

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
    setState((current) => ({
      ...current,
      loading: true,
      error: null,
      appended: null,
      firstPageRetry: null,
      filterResult: null,
    }));
    void load<T>(path, cursor, request.foreground).then((loaded) => {
      if (active.current === request) {
        if ('page' in loaded) {
          request.cursor = loaded.page.nextCursor;
          request.depth++;
        } else if (isAccessDenial(loaded.error)) {
          request.denied = true;
          request.cursor = null;
          request.depth = 0;
          onAccessDenied?.(loaded.error);
        }
        request.busy = false;
        setState((current) => (current.source === source ? applied(current, loaded, true, key) : current));
      }
    });
  }, [key, onAccessDenied, path, source, state.cursor]);

  const restart = useCallback((retry: boolean) => {
    if (active.current?.denied) return;
    active.current = null;
    setGeneration((current) => ({ id: current.id + 1, retry }));
  }, []);
  const reload = useCallback(() => restart(false), [restart]);
  const retryFirstPage = useCallback(() => restart(true), [restart]);
  const isDenied = useCallback(() => active.current?.denied === true, []);

  return {
    items: state.pages.flat(),
    loading: state.loading,
    error: state.error,
    refreshError: state.refreshError,
    accessDenied: isAccessDenial(state.error),
    isDenied,
    hasMore: state.cursor !== null,
    appended: state.appended,
    firstPageRetry: state.firstPageRetry,
    filterResult: state.filterResult === 'pending' ? null : state.filterResult,
    loadMore,
    reload,
    retryFirstPage,
    replace: (item, key) =>
      setState((current) => ({
        ...current,
        pages: current.pages.map((items) => items.map((existing) => (key(existing) === key(item) ? item : existing))),
      })),
    prepend: (item) =>
      setState((current) =>
        isAccessDenial(current.error) ||
        (key !== undefined && current.pages.some((page) => page.some((existing) => key(existing) === key(item))))
          ? current
          : { ...current, pages: [[item, ...(current.pages[0] ?? [])], ...current.pages.slice(1)] },
      ),
    remove: (predicate) =>
      setState((current) => ({
        ...current,
        pages: current.pages.map((items) => items.filter((item) => !predicate(item))),
      })),
  };
}
