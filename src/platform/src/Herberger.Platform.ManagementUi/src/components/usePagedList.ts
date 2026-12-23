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

interface ListSource {
  path: string;
  generation: number;
}

interface ListState<T> {
  source: ListSource;
  items: T[];
  cursor: string | null;
  loading: boolean;
  error: ApiError | null;
}

type Loaded<T> = { page: Page<T> } | { error: ApiError };

function unreadablePage(): Loaded<never> {
  return {
    error: new ApiError({
      type: 'about:blank',
      title: 'The list could not be read.',
      status: 0,
      detail: 'The list could not be read. Try again, and tell the club’s administrators if it keeps happening.',
    }),
  };
}

async function load<T>(path: string, cursor: string | null): Promise<Loaded<T>> {
  try {
    const { data } = await api<Page<T> | null | undefined>(pagePath(path, cursor));
    if (!Array.isArray(data?.items) || (data.nextCursor !== null && typeof data.nextCursor !== 'string')) {
      return unreadablePage();
    }
    return { page: data };
  } catch (caught) {
    return caught instanceof ApiError ? { error: caught } : unreadablePage();
  }
}

function applied<T>(state: ListState<T>, source: ListSource, loaded: Loaded<T>, append: boolean): ListState<T> {
  if (state.source !== source) {
    return state;
  }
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
  const [state, setState] = useState<ListState<T>>({
    source: { path, generation },
    items: [],
    cursor: null,
    loading: true,
    error: null,
  });
  const { source, cursor, loading } = state;

  // A new path or a reload starts over; resetting during render avoids showing the previous list's items.
  if (source.path !== path || source.generation !== generation) {
    setState({ source: { path, generation }, items: [], cursor: null, loading: true, error: null });
  }

  useEffect(() => {
    let cancelled = false;
    void load<T>(source.path, null).then((loaded) => {
      if (!cancelled) {
        setState((current) => applied(current, source, loaded, false));
      }
    });
    return () => {
      cancelled = true;
    };
  }, [source]);

  const loadMore = useCallback(() => {
    if (loading || cursor === null) {
      return;
    }
    setState((current) => ({ ...current, loading: true, error: null }));
    void load<T>(source.path, cursor).then((loaded) => setState((current) => applied(current, source, loaded, true)));
  }, [source, cursor, loading]);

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
