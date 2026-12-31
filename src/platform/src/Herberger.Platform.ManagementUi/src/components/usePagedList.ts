import { useCallback, useEffect, useState } from 'react';
import { api, ApiError, pagePath, type Page } from '../api/client';

export interface PagedList<T> {
  items: T[];
  loading: boolean;
  error: ApiError | null;
  hasMore: boolean;
  loadMore: () => void;
  reload: () => void;
  replace: (item: T, key: (item: T) => string) => void;
  prepend: (item: T) => void;
  remove: (predicate: (item: T) => boolean) => void;
}

interface ListState<T> {
  source: string;
  path: string;
  items: T[];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
  pagesToReload: number;
  pagesLoaded: number;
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
          : new ApiError(
              {
                type: 'about:blank',
                title: 'The list could not be loaded.',
                status: 0,
                detail: 'The list could not be loaded. Try again.',
              },
              { cause: caught },
            ),
    };
  }
}

async function loadPages<T>(path: string, count: number): Promise<Loaded<T>> {
  const items: T[] = [];
  let cursor: string | null = null;
  for (let index = 0; index < count; index++) {
    const loaded: Loaded<T> = await load<T>(path, cursor);
    if ('error' in loaded) return loaded;
    items.push(...loaded.page.items);
    cursor = loaded.page.nextCursor;
    if (cursor === null) break;
  }
  return { page: { items, nextCursor: cursor } };
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean): ListState<T> {
  return 'page' in loaded
    ? {
        ...state,
        items: append ? [...state.items, ...loaded.page.items] : loaded.page.items,
        cursor: loaded.page.nextCursor,
        loading: false,
        error: null,
        pagesLoaded: append ? state.pagesLoaded + 1 : state.pagesToReload,
      }
    : { ...state, loading: false, error: loaded.error };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(path: string, { keepRowsOnReload = false } = {}): PagedList<T> {
  const [generation, setGeneration] = useState(0);
  const source = `${path}#${generation}`;
  const initial: ListState<T> = {
    source,
    path,
    items: [],
    cursor: null,
    loading: true,
    error: null,
    pagesToReload: 1,
    pagesLoaded: 1,
  };
  const [state, setState] = useState(initial);

  // Keep loaded pages and their focused controls mounted when refreshing the same list.
  if (state.source !== source) {
    setState(
      keepRowsOnReload && state.path === path
        ? { ...state, source, loading: true, error: null, pagesToReload: state.pagesLoaded }
        : initial,
    );
  }

  const { pagesToReload } = state;
  useEffect(() => {
    let cancelled = false;
    void loadPages<T>(path, pagesToReload).then((loaded) => {
      if (!cancelled) {
        setState((current) => {
          if (current.source !== source) return current;
          const refreshed = 'error' in loaded ? { ...current, items: [], cursor: null } : current;
          return applied(refreshed, loaded, false);
        });
      }
    });
    return () => {
      cancelled = true;
    };
  }, [path, source, pagesToReload]);

  const loadMore = useCallback(() => {
    if (state.loading || state.cursor === null) {
      return;
    }
    setState((current) => ({ ...current, loading: true, error: null }));
    void load<T>(path, state.cursor).then((loaded) =>
      setState((current) => (current.source === source ? applied(current, loaded, true) : current)),
    );
  }, [path, source, state.cursor, state.loading]);

  return {
    items: state.items,
    loading: state.loading,
    error: state.error,
    hasMore: state.cursor !== null,
    loadMore,
    reload: () => setGeneration((g) => g + 1),
    replace: (item, key) =>
      setState((current) => ({
        ...current,
        items: current.items.map((existing) => (key(existing) === key(item) ? item : existing)),
      })),
    prepend: (item) => setState((current) => ({ ...current, items: [item, ...current.items] })),
    remove: (predicate) =>
      setState((current) => ({ ...current, items: current.items.filter((item) => !predicate(item)) })),
  };
}
