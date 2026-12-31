import type { ButtonHTMLAttributes } from 'react';

interface PendingButtonProps extends ButtonHTMLAttributes<HTMLButtonElement> {
  pending: boolean;
  pendingLabel: string;
}

/** A button that shows its pending state immediately: it is busy, disabled for input and says what is happening. */
export function PendingButton({ pending, pendingLabel, children, className, ...rest }: PendingButtonProps) {
  return (
    <button
      {...rest}
      className={className}
      aria-label={pending && rest['aria-label'] ? `${pendingLabel} (${rest['aria-label']})` : rest['aria-label']}
      aria-busy={pending}
      aria-disabled={pending || rest.disabled === true}
      onClick={pending ? (event) => event.preventDefault() : rest.onClick}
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
