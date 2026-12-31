import { useEffect, useState } from 'react';
import { api, apiBase } from '../api/client';

type CleanupStatus = { status: string; discovering: boolean; totalObjects: number; remainingObjects: number };
type CleanupReceipt = { path: string; name: string };

export function useMediaCleanup() {
  const [receipts, setReceipts] = useState<CleanupReceipt[]>([]);
  const track = (location: string | null, name: string) => {
    if (!location?.startsWith(`${apiBase}/media-deletions/`)) {
      return 'Cleanup could not be tracked; tell the Platform operator.';
    }
    const path = location.slice(apiBase.length);
    setReceipts((previous) => [...previous, { path, name }]);
    return 'Storage cleanup is tracked below.';
  };
  return { receipts, track };
}

export function MediaCleanup({ receipts }: { receipts: CleanupReceipt[] }) {
  return receipts.length === 0 ? null : (
    <section aria-label="Media cleanup">
      <h2>Media cleanup</h2>
      {receipts.map(({ path, name }) => (
        <Cleanup key={path} path={path} name={name} />
      ))}
    </section>
  );
}

function Cleanup({ path, name }: CleanupReceipt) {
  const [message, setMessage] = useState('Checking storage cleanup…');

  useEffect(() => {
    let active = true;
    let timer: ReturnType<typeof setTimeout>;
    const check = async () => {
      try {
        const { data } = await api<CleanupStatus>(path, { timeoutMs: 5_000 });
        if (!active) return;
        if (data.status === 'completed') {
          setMessage('Storage cleanup complete.');
          return;
        }
        const count = `${data.remainingObjects} of ${data.totalObjects} files found so far still need removal.`;
        setMessage(
          data.status === 'retrying'
            ? `Storage cleanup is retrying. ${count} If this continues, contact the Platform operator.`
            : `${data.discovering ? 'Finding stored files. ' : ''}${count}`,
        );
      } catch {
        if (!active) return;
        setMessage(
          'Storage cleanup could not be checked. Checking again; tell the Platform operator if this continues.',
        );
      }
      timer = setTimeout(() => void check(), 2_000);
    };

    void check();
    return () => {
      active = false;
      clearTimeout(timer);
    };
  }, [path]);

  return (
    <p role="status">
      {name}: {message}
    </p>
  );
}
