import { useEffect, useRef, type MouseEvent } from 'react';
import type { PagedList } from './usePagedList';

export function useListRetryFocus<T>(list: PagedList<T>) {
  const result = useRef<HTMLParagraphElement>(null);
  const requested = useRef(false);
  const { loading, isRetry, retry } = list;
  useEffect(() => {
    if (!loading && requested.current) {
      requested.current = false;
      if (isRetry && document.activeElement === document.body) {
        result.current?.focus();
      }
    }
  }, [isRetry, loading]);

  return {
    result,
    retry: (event: MouseEvent<HTMLButtonElement>) => {
      requested.current = document.activeElement === event.currentTarget;
      retry();
    },
  };
}
