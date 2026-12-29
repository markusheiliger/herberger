import { useEffect, useRef } from 'react';
import { PendingButton } from './PendingButton';

interface RecoveryProps {
  unconfirmed: boolean;
  canRetry: boolean;
  pending: boolean;
  checkAgain: () => Promise<boolean>;
  retryOriginal: () => Promise<boolean>;
}

export function CreationRecovery({ unconfirmed, canRetry, pending, checkAgain, retryOriginal }: RecoveryProps) {
  const result = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (unconfirmed) {
      result.current?.focus();
    }
  }, [unconfirmed, canRetry]);

  return unconfirmed ? (
    <div ref={result} tabIndex={-1} aria-label="Creation status" className="row-actions">
      <PendingButton type="button" pending={pending} pendingLabel="Checking…" onClick={() => void checkAgain()}>
        Check creation status again
      </PendingButton>
      {canRetry ? (
        <button type="button" disabled={pending} onClick={() => void retryOriginal()}>
          Retry original submission
        </button>
      ) : null}
    </div>
  ) : null;
}
