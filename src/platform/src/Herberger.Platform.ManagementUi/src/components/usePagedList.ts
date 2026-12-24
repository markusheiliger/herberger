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
  path: string;
  items: T[];
  cursor: string | null;
  request: { cursor: string | null } | null;
  error: ApiError | null;
}

type Loaded<T> = { page: Page<T> } | { error: ApiError };

const unreadablePage = new ApiError({
  type: 'about:blank',
  title: 'The list could not be read.',
  status: 0,
  detail: 'The list could not be read. Try again, and tell the club’s administrators if it keeps happening.',
});

async function load<T>(path: string, cursor: string | null): Promise<Loaded<T>> {
  try {
    const { data } = await api<Page<T> | null | undefined>(pagePath(path, cursor));
    return data != null &&
      Array.isArray(data.items) &&
      (data.nextCursor === null || typeof data.nextCursor === 'string')
      ? { page: data }
      : { error: unreadablePage };
  } catch (caught) {
    return { error: caught instanceof ApiError ? caught : unreadablePage };
  }
}

function applied<T>(state: ListState<T>, loaded: Loaded<T>, append: boolean): ListState<T> {
  return 'page' in loaded
    ? {
        ...state,
        items: append ? [...state.items, ...loaded.page.items] : loaded.page.items,
        cursor: loaded.page.nextCursor,
        request: null,
        error: null,
      }
    : { ...state, request: null, error: loaded.error };
}

function firstPage<T>(path: string): ListState<T> {
  return { path, items: [], cursor: null, request: { cursor: null }, error: null };
}

/** Loads a list page by page with "Load more" (docs/ux-conventions.md § Lists). */
export function usePagedList<T>(path: string): PagedList<T> {
  const [state, setState] = useState(() => firstPage<T>(path));

  // Reset before rendering so a changed filter never shows the previous list's items.
  if (state.path !== path) {
    setState(firstPage(path));
  }

  const { request } = state;
  useEffect(() => {
    if (request === null) {
      return;
    }
    let cancelled = false;
    void load<T>(path, request.cursor).then((loaded) => {
      if (!cancelled) {
        setState((current) =>
          current.request === request ? applied(current, loaded, request.cursor !== null) : current,
        );
      }
    });
    return () => {
      cancelled = true;
    };
  }, [path, request]);

  const loadMore = useCallback(() => {
    setState((current) =>
      current.path === path && current.request === null && current.cursor !== null
        ? { ...current, request: { cursor: current.cursor }, error: null }
        : current,
    );
  }, [path]);

  return {
    items: state.items,
    loading: request !== null,
    error: state.error,
    hasMore: state.cursor !== null,
    loadMore,
    reload: () => setState((current) => (current.path === path ? firstPage(path) : current)),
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
