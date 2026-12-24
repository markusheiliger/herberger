import { createContext, useCallback, useContext, useState, type ReactNode } from 'react';
import { useNotify } from './Notices';
import { usePollStatus } from './usePollStatus';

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
  const confirmedQueued = usePollStatus<MediaDeletion>(`/media-deletions/${deletion.id}`, (data) => {
    if (!data.complete) return false;
    notify('success', deletion.success);
    finish(deletion.id);
    return true;
  });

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
