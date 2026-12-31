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
export function usePagedList<T>(path: string): PagedList<T> {
  const [generation, setGeneration] = useState(0);
  const source = `${path}#${generation}`;
  const [state, setState] = useState<ListState<T>>({ source, items: [], cursor: null, loading: true, error: null });

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({ source, items: [], cursor: null, loading: true, error: null });
  }

  useEffect(() => {
    let cancelled = false;
    void load<T>(path, null).then((loaded) => {
      if (!cancelled) {
        setState((current) => applied(current, loaded, false));
      }
    });
    return () => {
      cancelled = true;
    };
  }, [path, generation]);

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
