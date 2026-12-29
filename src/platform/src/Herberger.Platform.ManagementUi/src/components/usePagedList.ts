import { useCallback, useEffect, useLayoutEffect, useRef, useState } from 'react';
import { api, ApiError, pagePath, type Page } from '../api/client';
import { useNotify } from './Notices';

export interface PagedList<T> {
  items: T[];
  loading: boolean;
  error: ApiError | null;
  hasMore: boolean;
  loadMore: () => void;
  reload: () => void;
  retry: () => void;
  isRetry: boolean;
  replace: (item: T, key: (item: T) => string) => void;
  update: (predicate: (item: T) => boolean, change: (item: T) => T) => void;
  prepend: (item: T) => void;
  remove: (predicate: (item: T) => boolean) => void;
}

interface ListState<T> {
  source: string;
  epoch: number;
  path: string;
  submitted: boolean;
  isRetry: boolean;
  items: T[];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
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
          : new ApiError({
              type: 'about:blank',
              title: 'The list could not be loaded.',
              status: 0,
              detail: 'The list could not be loaded. Try again.',
            }),
    };
  }
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean): ListState<T> {
  return 'page' in loaded
    ? {
        ...state,
        items: append ? [...state.items, ...loaded.page.items] : loaded.page.items,
        cursor: loaded.page.nextCursor,
        loading: false,
        error: null,
      }
    : { ...state, loading: false, error: loaded.error };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(path: string, label: string): PagedList<T> {
  const notify = useNotify();
  const [refresh, setRefresh] = useState({ generation: 0, retry: false });
  const source = `${path}#${refresh.generation}`;
  const [state, setState] = useState<ListState<T>>({
    source,
    epoch: 0,
    path,
    submitted: true,
    isRetry: false,
    items: [],
    cursor: null,
    loading: true,
    error: null,
  });
  const pageInFlight = useRef<number | null>(null);
  const currentEpoch = useRef<number | null>(null);
  const firstPageStarted = useRef<number | null>(null);

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({
      source,
      epoch: state.epoch + 1,
      path,
      submitted: state.path !== path || refresh.retry,
      isRetry: state.path === path && refresh.retry,
      items: state.path === path ? state.items : [],
      cursor: null,
      loading: true,
      error: null,
    });
  }

  const epoch = state.epoch;
  useLayoutEffect(() => {
    currentEpoch.current = epoch;
    return () => {
      currentEpoch.current = null;
    };
  }, [epoch]);

  const finish = useCallback(
    (loaded: Loaded<T>, submittedEpoch: number, operation: string, append: boolean, submitted: boolean) => {
      if (currentEpoch.current === submittedEpoch) {
        setState((current) => (current.epoch === submittedEpoch ? applied(current, loaded, append) : current));
      } else if (submitted) {
        if ('error' in loaded) {
          notify('error', `${operation}: ${loaded.error.message}`);
        } else {
          notify('success', `${operation}: ${loaded.page.items.length} entries loaded.`);
        }
      }
    },
    [notify],
  );

  useEffect(() => {
    if (firstPageStarted.current === epoch) {
      return;
    }
    firstPageStarted.current = epoch;
    const operation = state.isRetry ? `Retry loading ${label}` : `Load ${label}`;
    void load<T>(path, null).then((loaded) => finish(loaded, epoch, operation, false, state.submitted));
  }, [epoch, finish, label, path, state.isRetry, state.submitted]);

  const loadMore = useCallback(() => {
    if (state.cursor === null || state.loading || pageInFlight.current === state.epoch) {
      return;
    }
    pageInFlight.current = state.epoch;
    setState((current) => ({ ...current, loading: true, error: null }));
    void load<T>(path, state.cursor).then((loaded) => {
      if (pageInFlight.current === state.epoch) {
        pageInFlight.current = null;
      }
      finish(loaded, state.epoch, `Load more ${label}`, true, true);
    });
  }, [finish, label, path, state.epoch, state.cursor, state.loading]);

  const reload = useCallback(() => setRefresh((r) => ({ generation: r.generation + 1, retry: false })), []);

  return {
    items: state.items,
    loading: state.loading,
    error: state.error,
    hasMore: state.cursor !== null,
    loadMore,
    reload,
    retry: () => setRefresh((r) => ({ generation: r.generation + 1, retry: true })),
    isRetry: state.isRetry,
    replace: (item, key) =>
      setState((current) => ({
        ...current,
        items: current.items.map((existing) => (key(existing) === key(item) ? item : existing)),
      })),
    update: (predicate, change) =>
      setState((current) => ({
        ...current,
        items: current.items.map((item) => (predicate(item) ? change(item) : item)),
      })),
    prepend: (item) => setState((current) => ({ ...current, items: [item, ...current.items] })),
    remove: (predicate) =>
      setState((current) => ({ ...current, items: current.items.filter((item) => !predicate(item)) })),
  };
}
