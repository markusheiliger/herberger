import { useEffect, useId, useRef, type ReactNode } from 'react';

interface DialogProps {
  title: string;
  open: boolean;
  onClose: () => void;
  preventCancel?: boolean;
  children: ReactNode;
}

/** A modal dialog; Escape and "Cancel" close it, and focus returns to where it was. */
export function Dialog({ title, open, onClose, preventCancel = false, children }: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null);
  const titleId = useId();

  useEffect(() => {
    const dialog = ref.current;
    if (dialog === null) {
      return;
    }
    if (open && !dialog.open) {
      dialog.showModal();
      dialog.querySelector<HTMLElement>('[data-initial-focus]')?.focus();
    } else if (!open && dialog.open) {
      dialog.close();
    }
  }, [open]);

  return (
    <dialog
      ref={ref}
      aria-labelledby={titleId}
      onClose={onClose}
      onCancel={(event) => {
        if (preventCancel) {
          event.preventDefault();
        } else {
          onClose();
        }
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
  pending: boolean;
  pendingLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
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
  pending,
  pendingLabel,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  return (
    <Dialog title={title} open={open} onClose={onCancel}>
      <p>{message}</p>
      <div className="dialog-actions">
        <button type="button" data-initial-focus onClick={onCancel}>
          Cancel
        </button>
        <button type="button" className="danger" aria-busy={pending} onClick={pending ? undefined : onConfirm}>
          {pending ? pendingLabel : confirmLabel}
        </button>
      </div>
    </Dialog>
  );
}
