import { useEffect, useEffectEvent, useState } from 'react';
import { api } from '../api/client';

/** Poll while an operation remains pending. The callback returns true on a final status. */
export function usePollStatus<T>(path: string, update: (data: T) => boolean) {
  const onUpdate = useEffectEvent(update);
  const [confirmed, setConfirmed] = useState(true);

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      const result = await api<T>(path, { signal: controller.signal }).catch(() => null);
      if (controller.signal.aborted) return;
      if (result !== null && onUpdate(result.data)) return;
      setConfirmed(result !== null);
      timer = setTimeout(() => void poll(), 2000);
    };
    timer = setTimeout(() => void poll(), 2000);
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [path]);

  return confirmed;
}
