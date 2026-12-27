import type { ComponentPropsWithRef } from 'react';
import { FeedbackRegion, ModalFeedback } from './Notices';

type PendingButtonProps = ComponentPropsWithRef<'button'> & {
  pending: boolean;
  pendingLabel: string;
  pendingAnnouncement?: string | undefined;
} & ({ nameSuffix: string; children: string } | { nameSuffix?: undefined });

/** A button that shows its pending state immediately: it is busy, disabled for input and says what is happening. */
export function PendingButton({
  pending,
  pendingLabel,
  pendingAnnouncement,
  nameSuffix,
  children,
  'aria-label': ariaLabel,
  'aria-disabled': ariaDisabled,
  ...rest
}: PendingButtonProps) {
  const inactive = pending || rest.disabled === true || ariaDisabled === true || ariaDisabled === 'true';
  return (
    <>
      <button
        {...rest}
        aria-label={nameSuffix === undefined ? ariaLabel : `${pending ? pendingLabel : children}${nameSuffix}`}
        aria-busy={pending}
        aria-disabled={inactive}
        onClick={inactive ? (event) => event.preventDefault() : rest.onClick}
      >
        {pending ? (
          <>
            <span className="spinner" aria-hidden="true" />
            {pendingLabel}
          </>
        ) : (
          children
        )}
      </button>
      {pendingAnnouncement && <PendingAnnouncement message={pending ? pendingAnnouncement : ''} />}
    </>
  );
}

export function PendingAnnouncement({ message }: { message: string }) {
  return (
    <>
      <span className="visually-hidden" aria-live="polite" aria-atomic="true">
        {message}
      </span>
      <ModalFeedback>
        <FeedbackRegion>{message && <p>{message}</p>}</FeedbackRegion>
      </ModalFeedback>
    </>
  );
}
