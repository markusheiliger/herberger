import { useCallback, useEffect, useRef, useState } from 'react';
import { ApiError, isAccessDenial, pagePath, withReadDeadline, type Page } from '../api/client';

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

type Loaded<T> = { pages: [T[], ...T[][]]; cursor: string | null } | { error: ApiError };
type ReadIntent = 'first' | 'reload' | 'retry' | 'more' | 'rebase';

interface ActiveList<T> {
  path: string;
  cursor: string | null;
  depth: number;
  denied: boolean;
  needsRebase: boolean;
  reloadFailed: boolean;
  foreground: { intent: ReadIntent; controller: AbortController } | null;
  refresh: Refresh<T> | null;
}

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

async function load<T>(
  path: string,
  cursor: string | null,
  controller: AbortController,
  limit = 1,
): Promise<Loaded<T>> {
  const timedOut = new ApiError({ type: 'about:blank', status: 0, title: 'Loading the list timed out. Try again.' });
  try {
    return await withReadDeadline(
      async (read) => {
        const { data: first } = await read<Page<T>>(pagePath(path, cursor));
        const pages: [T[], ...T[][]] = [first.items];
        let next = first.nextCursor;
        while (next !== null && pages.length < limit) {
          const { data } = await read<Page<T>>(pagePath(path, next));
          pages.push(data.items);
          next = data.nextCursor;
        }
        return { pages, cursor: next };
      },
      controller,
      timedOut,
    );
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
  return { ...initialList<T>(state.path), loading: false, error };
}

function applied<T>(state: ListState<T>, page: Page<T>, append: boolean, key?: (item: T) => string): ListState<T> {
  let pages = append ? state.pages : [];
  let items = page.items;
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
    cursor: page.nextCursor,
    loading: false,
    error: null,
    appended: append ? items.length : null,
    firstPageRetry:
      !append && state.firstPageRetry === 'pending'
        ? page.items.length > 0 || page.nextCursor !== null
          ? 'loaded'
          : 'empty'
        : null,
    // Snapshot the explicit filter result so background refreshes do not change its announcement.
    filterResult:
      !append && state.filterResult === 'pending'
        ? items.length > 0 || page.nextCursor !== null
          ? 'loaded'
          : 'empty'
        : null,
  };
}

function initialList<T>(path: string): ListState<T> {
  return {
    path,
    pages: [[]],
    cursor: null,
    loading: true,
    error: null,
    appended: null,
    refreshError: false,
    firstPageRetry: null,
    filterResult: null,
  };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(
  path: string,
  { key, live = false, announceFilterChanges = false, onAccessDenied }: PagedListOptions<T> = {},
): PagedList<T> & { isDenied: () => boolean } {
  const [state, setState] = useState(() => initialList<T>(path));
  const active = useRef<ActiveList<T> | null>(null);

  if (state.path !== path) {
    setState({
      ...initialList<T>(path),
      filterResult: announceFilterChanges ? 'pending' : null,
    });
  }

  const read = useCallback(
    (request: ActiveList<T>, intent: ReadIntent) => {
      request.foreground?.controller.abort();
      request.refresh?.controller.abort();
      request.refresh = null;
      const foreground = { intent, controller: new AbortController() };
      request.foreground = foreground;
      const { path, depth } = request;
      const append = intent === 'more' || intent === 'rebase';
      if (!append) {
        request.cursor = null;
        request.depth = 0;
        request.needsRebase = false;
      }
      // A reload makes the old cursor suspect. Rebuild the loaded prefix and one more page
      // from fresh cursors, then publish them together as the result of the original action.
      void load<T>(
        path,
        intent === 'more' ? request.cursor : null,
        foreground.controller,
        intent === 'rebase' ? depth + 1 : 1,
      ).then((loaded) => {
        if (active.current !== request || request.foreground !== foreground) return;
        request.foreground = null;
        if ('error' in loaded) {
          const { error } = loaded;
          if (isAccessDenial(error)) {
            request.denied = true;
            request.cursor = null;
            request.depth = 0;
            onAccessDenied?.(error);
            setState((current) => (current.path === path ? denied(current, error) : current));
          } else {
            request.needsRebase = intent === 'rebase';
            if (intent === 'reload') request.reloadFailed = true;
            setState((current) =>
              current.path === path
                ? { ...current, loading: false, error, firstPageRetry: null, filterResult: null }
                : current,
            );
          }
          return;
        }
        const { pages, cursor } = loaded;
        request.cursor = cursor;
        request.depth = intent === 'more' ? depth + 1 : pages.length;
        request.needsRebase = false;
        request.reloadFailed = false;
        setState((current) => {
          if (current.path !== path) return current;
          if (intent !== 'rebase') {
            return applied(current, { items: pages[0], nextCursor: cursor }, append, key);
          }
          const seen = new Set<string>();
          const fresh = key === undefined ? pages : pages.map((items) => unique(items, key, seen));
          return { ...current, pages: fresh, cursor, loading: false, appended: fresh[depth]?.length ?? 0 };
        });
      });
    },
    [key, onAccessDenied],
  );

  const startRead = useCallback(
    (request: ActiveList<T>, intent: ReadIntent) => {
      setState((current) => ({
        ...(intent === 'more' || intent === 'rebase' ? current : initialList<T>(request.path)),
        loading: true,
        error: null,
        refreshError: false,
        appended: null,
        firstPageRetry: intent === 'retry' ? 'pending' : null,
        filterResult:
          (intent === 'first' || intent === 'reload') && current.filterResult === 'pending' ? 'pending' : null,
      }));
      read(request, intent);
    },
    [read],
  );

  useEffect(() => {
    const request: ActiveList<T> = {
      path,
      cursor: null,
      depth: 0,
      denied: false,
      needsRebase: false,
      reloadFailed: false,
      foreground: null,
      refresh: null,
    };
    active.current = request;
    read(request, 'first');
    return () => {
      active.current = null;
      request.foreground?.controller.abort();
    };
  }, [live, path, read]);

  useEffect(() => {
    const request = active.current;
    if (!live || key === undefined || request === null) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    const refresh = async () => {
      if (request.denied) return;
      if (request.foreground === null && (request.depth > 0 || request.reloadFailed)) {
        // Walk fresh cursors from the head, one request per tick, and publish the prefix together.
        const draft = (request.refresh ??= { pages: [], cursor: null, controller: new AbortController() });
        const loaded = await load<T>(path, draft.cursor, draft.controller);
        if (stopped || active.current !== request) return;
        if (request.refresh === draft) {
          if (!('error' in loaded)) {
            draft.pages.push(loaded.pages[0]);
            draft.cursor = loaded.cursor;
            if (draft.cursor === null || draft.pages.length === Math.max(1, request.depth)) {
              request.refresh = null;
              const { cursor } = draft;
              const { needsRebase, reloadFailed } = request;
              if (reloadFailed) {
                request.depth = draft.pages.length;
                request.reloadFailed = false;
              }
              // A poll only refreshes the loaded prefix. Keep the failed paging action retryable,
              // even if that prefix now reaches the end of the list.
              if (!needsRebase) request.cursor = cursor;
              const seen = new Set<string>();
              const pages = draft.pages.map((items) => unique(items, key, seen));
              setState((current) =>
                current.path === path
                  ? {
                      ...current,
                      pages,
                      cursor: needsRebase ? current.cursor : cursor,
                      error: reloadFailed || (!needsRebase && cursor === null) ? null : current.error,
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
              setState((current) => (current.path === path ? denied(current, error) : current));
              return;
            }
            setState((current) => (current.path === path ? { ...current, refreshError: true } : current));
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
  }, [key, live, onAccessDenied, path]);

  const loadMore = useCallback(() => {
    const request = active.current;
    if (
      request === null ||
      request.path !== path ||
      request.foreground !== null ||
      request.cursor === null ||
      request.cursor !== state.cursor
    ) {
      return;
    }
    startRead(request, request.needsRebase ? 'rebase' : 'more');
  }, [path, startRead, state.cursor]);

  const reload = useCallback(() => {
    const request = active.current;
    if (request === null || request.denied) return;
    const intent = request.foreground?.intent;
    startRead(request, intent === 'more' || intent === 'rebase' ? 'rebase' : intent === 'retry' ? 'retry' : 'reload');
  }, [startRead]);
  const retryFirstPage = useCallback(() => {
    const request = active.current;
    if (request !== null && !request.denied && request.foreground === null) startRead(request, 'retry');
  }, [startRead]);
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
