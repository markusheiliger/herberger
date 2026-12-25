import type { ButtonHTMLAttributes } from 'react';

interface PendingButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  pending: boolean;
  pendingLabel: string;
}

/** A button that shows its pending state immediately: it is busy, disabled for input and says what is happening. */
export function PendingButton({
  pending,
  pendingLabel,
  children,
  'aria-disabled': ariaDisabled,
  ...rest
}: PendingButtonProps) {
  const inactive = pending || rest.disabled === true || ariaDisabled === true || ariaDisabled === 'true';
  return (
    <button
      {...rest}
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
  );
}
