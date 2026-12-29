import { useEffect, useRef, type MouseEvent, type RefObject } from 'react';
import type { PagedList } from './usePagedList';

export function useListRetryFocus<T>(list: PagedList<T>, resultRef: RefObject<HTMLParagraphElement | null>) {
  const requested = useRef(false);
  const { loading, isRetry, retry } = list;
  useEffect(() => {
    if (!loading && requested.current) {
      requested.current = false;
      if (isRetry && document.activeElement === document.body) {
        resultRef.current?.focus();
      }
    }
  }, [isRetry, loading, resultRef]);

  return (event: MouseEvent<HTMLButtonElement>) => {
    requested.current = document.activeElement === event.currentTarget;
    retry();
  };
}
