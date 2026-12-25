import { useLayoutEffect, useRef, type RefObject } from 'react';
import { PendingButton } from './PendingButton';

export function CreationButtons({
  action,
  submitLabel,
  pendingLabel,
  checkLabel,
  checkingLabel,
  retryLabel,
  submitRef,
}: {
  action: {
    pending: boolean;
    unconfirmed: boolean;
    canRetry: boolean;
    operation: 'submit' | 'check' | 'retry';
    check: () => void;
    retry: () => void;
  };
  submitLabel: string;
  pendingLabel: string;
  checkLabel: string;
  checkingLabel: string;
  retryLabel: string;
  submitRef?: RefObject<HTMLButtonElement | null>;
}) {
  const localSubmit = useRef<HTMLButtonElement>(null);
  const submit = submitRef ?? localSubmit;
  const check = useRef<HTMLButtonElement>(null);
  const focusedRecovery = useRef<HTMLButtonElement | null>(null);
  useLayoutEffect(() => {
    const button = focusedRecovery.current;
    if (button && !button.isConnected) {
      focusedRecovery.current = null;
      if (document.activeElement === document.body) (check.current ?? submit.current)?.focus();
    }
  }, [action.unconfirmed, action.canRetry, submit]);

  return (
    <>
      <PendingButton
        ref={submit}
        type="submit"
        pending={action.pending && !action.unconfirmed}
        pendingLabel={pendingLabel}
        aria-disabled={action.unconfirmed}
      >
        {submitLabel}
      </PendingButton>
      {action.unconfirmed && (
        <PendingButton
          ref={check}
          type="button"
          pending={action.pending && action.operation === 'check'}
          aria-disabled={action.pending}
          pendingLabel={checkingLabel}
          onFocus={(event) => (focusedRecovery.current = event.currentTarget)}
          onClick={action.check}
        >
          {checkLabel}
        </PendingButton>
      )}
      {action.canRetry && (
        <PendingButton
          type="button"
          pending={action.pending && action.operation === 'retry'}
          aria-disabled={action.pending}
          pendingLabel={pendingLabel}
          onFocus={(event) => (focusedRecovery.current = event.currentTarget)}
          onClick={action.retry}
        >
          {retryLabel}
        </PendingButton>
      )}
    </>
  );
}
