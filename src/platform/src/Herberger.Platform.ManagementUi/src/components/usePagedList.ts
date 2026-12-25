import { useCallback, useEffect, useRef, useState } from 'react';
import { api, ApiError, pagePath, type Page } from '../api/client';

export interface PagedList<T> {
  items: T[];
  loading: boolean;
  error: ApiError | null;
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
  items: T[];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
  appended: number | null;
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
        items: append ? [...state.items, ...loaded.page.items] : loaded.page.items,
        cursor: loaded.page.nextCursor,
        loading: false,
        error: null,
        appended: append ? loaded.page.items.length : null,
      }
    : { ...state, loading: false, error: loaded.error };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(path: string): PagedList<T> {
  const [generation, setGeneration] = useState(0);
  const source = `${path}#${generation}`;
  const [state, setState] = useState<ListState<T>>({
    source,
    items: [],
    cursor: null,
    loading: true,
    error: null,
    appended: null,
  });
  const active = useRef<{ source: string; cursor: string | null; busy: boolean } | null>(null);

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (state.source !== source) {
    setState({ source, items: [], cursor: null, loading: true, error: null, appended: null });
  }

  useEffect(() => {
    const request = { source, cursor: null as string | null, busy: true };
    active.current = request;
    void load<T>(path, null).then((loaded) => {
      if (active.current === request) {
        request.cursor = 'page' in loaded ? loaded.page.nextCursor : null;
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
    request.busy = true;
    setState((current) => ({ ...current, loading: true, error: null, appended: null }));
    void load<T>(path, request.cursor).then((loaded) => {
      if (active.current === request) {
        if ('page' in loaded) {
          request.cursor = loaded.page.nextCursor;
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

  return {
    items: state.items,
    loading: state.loading,
    error: state.error,
    hasMore: state.cursor !== null,
    appended: state.appended,
    loadMore,
    reload,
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
