import { createContext, useCallback, useContext, useEffect, useState, type ReactNode } from 'react';
import { api } from '../api/client';
import { useNotify } from './Notices';

export interface MediaDeletion {
  id: string;
  complete: boolean;
}

interface QueuedDeletion {
  id: string;
  label: string;
  success: string;
}

const QueueContext = createContext<(deletion: QueuedDeletion) => void>(() => {
  throw new Error('Media deletion tracking requires the signed-in application shell.');
});

function DeletionProgress({ deletion, finish }: { deletion: QueuedDeletion; finish: (id: string) => void }) {
  const notify = useNotify();
  const [confirmedQueued, setConfirmedQueued] = useState(true);

  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    const poll = async () => {
      try {
        const { data } = await api<MediaDeletion>(`/media-deletions/${deletion.id}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (data.complete) {
          notify('success', deletion.success);
          finish(deletion.id);
          return;
        }
        setConfirmedQueued(true);
      } catch {
        if (controller.signal.aborted) return;
        setConfirmedQueued(false);
      }
      timer = setTimeout(() => void poll(), 2000);
    };
    timer = setTimeout(() => void poll(), 2000);
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [deletion, finish, notify]);

  return (
    <p aria-live="polite">
      {deletion.label} is hidden.{' '}
      {confirmedQueued ? 'Storage removal is queued.' : 'Storage removal could not be confirmed yet.'}
    </p>
  );
}

export function MediaDeletionProvider({ children }: { children: ReactNode }) {
  const [queued, setQueued] = useState<QueuedDeletion[]>([]);
  const add = useCallback((deletion: QueuedDeletion) => setQueued((current) => [...current, deletion]), []);
  const finish = useCallback((id: string) => setQueued((current) => current.filter((item) => item.id !== id)), []);

  return (
    <QueueContext.Provider value={add}>
      {queued.map((deletion) => (
        <DeletionProgress key={deletion.id} deletion={deletion} finish={finish} />
      ))}
      {children}
    </QueueContext.Provider>
  );
}

export function useQueueMediaDeletion() {
  return useContext(QueueContext);
}
