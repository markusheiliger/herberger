import { useEffect, useState } from 'react';
import { api, ApiError } from '../api/client';
import type { MediaDeletion } from '../api/types';
import { useNotify } from './Notices';

export interface TrackedMediaDeletion {
  deletion: MediaDeletion;
  label: string;
}

export function MediaCleanupStatus({ deletion, label }: TrackedMediaDeletion) {
  const { id } = deletion;
  const [progress, setProgress] = useState(deletion);
  const [unavailable, setUnavailable] = useState('');
  const notify = useNotify();

  useEffect(() => {
    let stopped = false;
    let retrying = false;
    let statusUnavailable = false;
    let timer: ReturnType<typeof setTimeout>;
    const check = async () => {
      try {
        const { data } = await api<MediaDeletion>(`/media-deletions/${id}`);
        if (stopped) return;
        setProgress(data);
        setUnavailable('');
        statusUnavailable = false;
        if (data.status === 'completed') {
          notify('success', `${label}: storage cleanup complete.`);
          return;
        }
        if (data.status === 'retrying' && !retrying) {
          notify(
            'error',
            `${label}: storage cleanup failed and will retry automatically. If this persists, tell the Platform operator.`,
          );
        }
        retrying = data.status === 'retrying';
      } catch (error) {
        if (stopped) return;
        const missing = error instanceof ApiError && error.status === 404;
        const message = missing
          ? 'Cleanup status could not be found. Ask the Platform operator to check media cleanup.'
          : 'Cleanup status is unavailable. It will be checked again automatically.';
        setUnavailable(message);
        if (!statusUnavailable) {
          notify('error', `${label}: ${message}`);
          statusUnavailable = true;
        }
        if (missing) return;
      }
      timer = setTimeout(() => void check(), 1000);
    };
    timer = setTimeout(() => void check(), 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [id, label, notify]);

  return (
    <p>
      {label}:{' '}
      {unavailable ||
        (progress.status === 'completed'
          ? 'Storage cleanup complete.'
          : `${progress.totalObjects - progress.remainingObjects} of ${progress.totalObjects} stored files removed.${
              progress.status === 'retrying' ? ' Retrying after a storage error.' : ''
            }`)}
    </p>
  );
}
