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

  const run = async (operation: () => Promise<boolean>) => {
    const success = await operation();
    if (success) {
      requestAnimationFrame(() => document.querySelector<HTMLElement>('.notice-success')?.focus());
    }
  };

  return unconfirmed ? (
    <div ref={result} tabIndex={-1} aria-label="Creation status" className="row-actions">
      <PendingButton type="button" pending={pending} pendingLabel="Checking…" onClick={() => void run(checkAgain)}>
        Check creation status again
      </PendingButton>
      {canRetry ? (
        <button type="button" disabled={pending} onClick={() => void run(retryOriginal)}>
          Retry original submission
        </button>
      ) : null}
    </div>
  ) : null;
}
