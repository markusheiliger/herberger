import { useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';

interface DialogProps {
  title: string;
  open: boolean;
  onClose: () => void;
  children: ReactNode;
  focusFallback?: RefObject<HTMLElement | null>;
}

/** A modal dialog that restores focus to its opener or a nearby landmark. */
export function Dialog({ title, open, onClose, children, focusFallback }: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null);
  const opener = useRef<HTMLElement | null>(null);
  const titleId = useId();

  useLayoutEffect(() => {
    const dialog = ref.current;
    if (dialog === null) {
      return;
    }
    if (open && !dialog.open) {
      opener.current = document.activeElement instanceof HTMLElement ? document.activeElement : null;
      dialog.showModal();
      dialog.querySelector<HTMLElement>('[data-initial-focus]')?.focus();
    } else if (!open && dialog.open) {
      dialog.close();
      if (opener.current?.isConnected && !opener.current.matches(':disabled')) {
        opener.current.focus();
      }
      if (opener.current !== document.activeElement) {
        focusFallback?.current?.focus();
      }
    }
  }, [open, focusFallback]);

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault();
        onClose();
      }}
    >
      {open ? (
        <>
          <h2 id={titleId}>{title}</h2>
          {children}
        </>
      ) : null}
    </dialog>
  );
}

interface ConfirmDialogProps {
  open: boolean;
  title: string;
  message: string;
  confirmLabel: string;
  pendingLabel: string;
  onConfirm: () => Promise<void>;
  onCancel: () => void;
  focusFallback: RefObject<HTMLElement | null>;
}

/**
 * Confirms a destructive action (docs/ux-conventions.md § Destructive actions): the message names the item and
 * the consequence, the confirming button repeats the action, and "Cancel" has focus when it opens.
 */
export function ConfirmDialog({
  open,
  title,
  message,
  confirmLabel,
  pendingLabel,
  onConfirm,
  onCancel,
  focusFallback,
}: ConfirmDialogProps) {
  const [pending, setPending] = useState(false);
  const cancel = () => {
    if (!pending) onCancel();
  };
  const confirm = async () => {
    if (pending) return;
    setPending(true);
    try {
      await onConfirm();
      onCancel();
    } finally {
      setPending(false);
    }
  };

  return (
    <Dialog title={title} open={open} onClose={cancel} focusFallback={focusFallback}>
      <p>{message}</p>
      <div className="dialog-actions">
        <button type="button" data-initial-focus disabled={pending} onClick={cancel}>
          Cancel
        </button>
        <button
          type="button"
          className="danger"
          aria-disabled={pending}
          aria-busy={pending}
          onClick={() => void confirm()}
        >
          {pending ? pendingLabel : confirmLabel}
        </button>
      </div>
    </Dialog>
  );
}
