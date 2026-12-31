import { useLayoutEffect, useRef } from 'react';
import { PendingButton } from './PendingButton';

interface Props {
  checked: boolean;
  recovery: 'missing' | 'unavailable' | undefined;
  pending: boolean;
  onCheck: () => void;
  onRetry: () => void;
}

export function CreationStatus({ checked, recovery, pending, onCheck, onRetry }: Props) {
  const result = useRef<HTMLParagraphElement>(null);
  useLayoutEffect(() => {
    if (checked && !pending) {
      result.current?.focus();
    }
  }, [checked, pending, recovery]);

  if (!checked && recovery === undefined) {
    return null;
  }

  return (
    <div>
      <p ref={result} tabIndex={-1} aria-live={recovery === undefined ? 'polite' : 'assertive'}>
        {pending
          ? 'Checking the previous submission…'
          : recovery === undefined
            ? 'The previous submission was confirmed.'
            : recovery === 'missing'
              ? 'The record was not found. You can retry the original submission or check again.'
              : 'The record could not be checked. Check again before retrying.'}
      </p>
      {recovery === undefined ? null : (
        <>
          <PendingButton type="button" pending={pending} pendingLabel="Checking…" onClick={onCheck}>
            Check submission
          </PendingButton>
          {recovery === 'missing' ? (
            <PendingButton type="button" pending={pending} pendingLabel="Retrying…" onClick={onRetry}>
              Retry original submission
            </PendingButton>
          ) : null}
        </>
      )}
    </div>
  );
}
