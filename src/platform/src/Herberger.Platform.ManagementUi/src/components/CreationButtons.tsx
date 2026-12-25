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
  const activated = useRef<HTMLButtonElement | null>(null);
  useLayoutEffect(() => {
    const button = activated.current;
    if (button && !button.isConnected) {
      activated.current = null;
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
          onClick={(event) => {
            activated.current = event.currentTarget;
            action.check();
          }}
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
          onClick={(event) => {
            activated.current = event.currentTarget;
            action.retry();
          }}
        >
          {retryLabel}
        </PendingButton>
      )}
    </>
  );
}
