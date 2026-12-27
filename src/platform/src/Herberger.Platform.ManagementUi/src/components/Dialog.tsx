import { useCallback, useId, useLayoutEffect, useRef, useState, type ReactNode, type RefObject } from 'react';
import { FeedbackRegion, FeedbackSurface, useRegisterModalFeedback } from './Notices';
import { PendingButton } from './PendingButton';

interface DialogProps {
  title: string;
  open: boolean;
  onClose: () => void;
  children: ReactNode;
  focusFallback?: RefObject<HTMLElement | null>;
  focusOpener?: RefObject<HTMLElement | null>;
}

/** A modal dialog that restores focus to its opener or a nearby landmark. */
export function Dialog({ title, open, onClose, children, focusFallback, focusOpener }: DialogProps) {
  const ref = useRef<HTMLDialogElement>(null);
  const feedback = useRef<HTMLDivElement>(null);
  const errors = useRef<HTMLDivElement>(null);
  const [surface, setSurface] = useState<HTMLDivElement | null>(null);
  const attachFeedback = useCallback((node: HTMLDivElement | null) => {
    feedback.current = node;
    setSurface(node);
  }, []);
  const titleId = useId();
  const registerFeedback = useRegisterModalFeedback();

  useLayoutEffect(() => {
    const dialog = ref.current;
    if (dialog === null || !open) {
      return;
    }
    const opener = focusOpener?.current ?? document.activeElement;
    const fallback = focusFallback?.current;
    dialog.showModal();
    dialog.querySelector<HTMLElement>('[data-initial-focus]')?.focus();
    const updates = feedback.current;
    const errorTarget = errors.current;
    const unregister =
      updates === null || errorTarget === null ? undefined : registerFeedback?.({ updates, errors: errorTarget });
    return () => {
      unregister?.();
      dialog.close();
      // Wait for the commit to finish: the action may have removed the opener's row button.
      queueMicrotask(() => {
        if (dialog.open || document.activeElement?.closest('dialog[open]')) return;
        if (
          opener instanceof HTMLElement &&
          opener !== document.body &&
          opener.isConnected &&
          !opener.matches(':disabled')
        ) {
          opener.focus();
          if (opener === document.activeElement) return;
        }
        if (fallback?.isConnected) fallback.focus();
      });
    };
  }, [open, focusFallback, focusOpener, registerFeedback]);

  return (
    <dialog
      className="app-dialog"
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
          <FeedbackSurface.Provider value={surface}>{children}</FeedbackSurface.Provider>
          <div className="modal-feedback">
            <div ref={attachFeedback} />
            <FeedbackRegion error>
              <div ref={errors} />
            </FeedbackRegion>
          </div>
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
        <PendingButton
          type="button"
          className="danger"
          pending={pending}
          pendingLabel={pendingLabel}
          pendingAnnouncement={pendingLabel}
          onClick={() => void confirm()}
        >
          {confirmLabel}
        </PendingButton>
      </div>
    </Dialog>
  );
}
