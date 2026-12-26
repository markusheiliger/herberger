import { useLayoutEffect, useRef, type RefObject } from 'react';
import type { ApiError } from '../api/client';
import { AccessDeniedNotice } from './AccessDeniedNotice';
import { PendingButton } from './PendingButton';

export function CreationButtons({
  action,
  submitLabel,
  pendingLabel,
  checkLabel,
  checkingLabel,
  retryLabel,
  submitRef,
  blocked = false,
}: {
  action: {
    pending: boolean;
    denial: ApiError | null;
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
  blocked?: boolean;
}) {
  const localSubmit = useRef<HTMLButtonElement>(null);
  const submit = submitRef ?? localSubmit;
  const check = useRef<HTMLButtonElement>(null);
  const notice = useRef<HTMLParagraphElement>(null);
  const focusedButton = useRef<HTMLButtonElement | null>(null);
  useLayoutEffect(() => {
    const button = focusedButton.current;
    if (button && !button.isConnected) {
      focusedButton.current = null;
      if (document.activeElement === document.body) (notice.current ?? check.current ?? submit.current)?.focus();
    }
  }, [action.unconfirmed, action.canRetry, action.denial, submit]);

  if (action.denial !== null) {
    return (
      <AccessDeniedNotice
        ref={notice}
        error={action.denial}
        resource="the submitted record"
        context={action.unconfirmed ? 'The submission could not be confirmed.' : 'The submission was denied.'}
      />
    );
  }

  return (
    <>
      <PendingButton
        ref={submit}
        type="submit"
        pending={action.pending && !action.unconfirmed}
        pendingLabel={pendingLabel}
        pendingAnnouncement={pendingLabel}
        aria-disabled={blocked || action.unconfirmed}
        onFocus={(event) => (focusedButton.current = event.currentTarget)}
      >
        {submitLabel}
      </PendingButton>
      {action.unconfirmed && (
        <PendingButton
          ref={check}
          type="button"
          pending={action.pending && action.operation === 'check'}
          aria-disabled={blocked || action.pending}
          pendingLabel={checkingLabel}
          pendingAnnouncement={checkingLabel}
          onFocus={(event) => (focusedButton.current = event.currentTarget)}
          onClick={action.check}
        >
          {checkLabel}
        </PendingButton>
      )}
      {action.canRetry && (
        <PendingButton
          type="button"
          pending={action.pending && action.operation === 'retry'}
          aria-disabled={blocked || action.pending}
          pendingLabel={pendingLabel}
          pendingAnnouncement={pendingLabel}
          onFocus={(event) => (focusedButton.current = event.currentTarget)}
          onClick={action.retry}
        >
          {retryLabel}
        </PendingButton>
      )}
    </>
  );
}
