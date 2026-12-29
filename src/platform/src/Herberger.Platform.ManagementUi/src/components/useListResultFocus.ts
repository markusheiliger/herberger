import { useEffect, useLayoutEffect, useRef, type MouseEvent, type RefObject } from 'react';
import type { PagedList } from './usePagedList';

export function useListResultFocus<T>(list: PagedList<T>, resultRef: RefObject<HTMLParagraphElement | null>) {
  const requested = useRef<{ button: HTMLButtonElement; firstPage: boolean } | null>(null);
  const { loading, isRetry, hasMore, error, loadMore, retry } = list;

  useEffect(() => {
    const focusMoved = (event: FocusEvent) => {
      if (requested.current !== null && event.target !== requested.current.button) {
        requested.current = null;
      }
    };
    document.addEventListener('focusin', focusMoved);
    return () => document.removeEventListener('focusin', focusMoved);
  }, []);

  useLayoutEffect(() => {
    if (!loading && requested.current !== null) {
      const { button, firstPage } = requested.current;
      requested.current = null;
      const finished = firstPage ? isRetry : !hasMore && error === null;
      if (finished && !button.isConnected && document.activeElement === document.body) {
        resultRef.current?.focus();
      }
    }
  }, [error, hasMore, isRetry, loading, resultRef]);

  const submit = (event: MouseEvent<HTMLButtonElement>, firstPage: boolean) => {
    if (!loading) {
      const button = event.currentTarget;
      requested.current = document.activeElement === button ? { button, firstPage } : null;
      if (firstPage) {
        retry();
      } else {
        loadMore();
      }
    }
  };

  return {
    retry: (event: MouseEvent<HTMLButtonElement>) => submit(event, true),
    loadMore: (event: MouseEvent<HTMLButtonElement>) => submit(event, false),
  };
}
