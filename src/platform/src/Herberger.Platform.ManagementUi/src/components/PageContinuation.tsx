import { useLayoutEffect, useRef, type ReactNode } from 'react';
import type { PagedList } from './usePagedList';

interface Props<T> {
  list: PagedList<T>;
  focusAfterLastPage: () => void;
  loadingLabel?: string;
  loadLabel?: string;
  retryLabel?: string;
  disabled?: boolean;
  children?: ReactNode;
}

export function PageContinuation<T>({
  list,
  focusAfterLastPage,
  loadingLabel = 'Loading…',
  loadLabel = 'Load more',
  retryLabel = 'Retry loading more',
  disabled = false,
  children,
}: Props<T>) {
  const focusedLoad = useRef(false);
  const finalPage = list.appended !== null && !list.hasMore;
  useLayoutEffect(() => {
    if (!list.hasMore && focusedLoad.current && document.activeElement === document.body) {
      focusAfterLastPage();
    }
    if (!list.hasMore) focusedLoad.current = false;
  }, [focusAfterLastPage, list.hasMore]);

  return (
    <>
      <p aria-live="polite" className="list-status">
        {list.loading
          ? loadingLabel
          : list.appended !== null
            ? `${list.appended} more ${list.appended === 1 ? 'item' : 'items'} loaded. ${list.items.length} shown.${finalPage ? ' No more items.' : ''}`
            : ''}
      </p>
      {children}
      {list.hasMore ? (
        <button
          type="button"
          onFocus={() => {
            focusedLoad.current = true;
          }}
          onBlur={(event) => {
            if (event.relatedTarget !== null && event.relatedTarget !== document.body) focusedLoad.current = false;
          }}
          onClick={() => {
            if (!list.loading && !disabled) list.loadMore();
          }}
          aria-busy={list.loading}
          aria-disabled={list.loading || disabled}
        >
          {list.loading ? 'Loading…' : list.error !== null ? retryLabel : loadLabel}
        </button>
      ) : null}
    </>
  );
}
