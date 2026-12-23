import { useEffect, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { Dialog } from './Dialog';
import { PendingButton } from './PendingButton';
import { useAction } from './useAction';

interface Props<T> {
  record: T;
  title: string;
  refreshLabel: string;
  pendingLabel: string;
  staleMessage?: string | undefined;
  message: (record: T) => string;
  review: (record: T) => string;
  unavailable: (record: T) => string | undefined;
  reload: () => Promise<T>;
  save: (record: T) => Promise<string>;
  onClose: () => void;
}

/** Requires an explicit new decision after a stale write, using the refreshed record. */
export function ReviewChangeDialog<T>({
  record,
  title,
  refreshLabel,
  pendingLabel,
  staleMessage,
  message,
  review,
  unavailable,
  reload,
  save,
  onClose,
}: Props<T>) {
  const action = useAction({ notifyError: false });
  const refresh = useAction({ notifyError: false });
  const [current, setCurrent] = useState(record);
  const [reviewed, setReviewed] = useState(false);
  const [stale, setStale] = useState(staleMessage);
  const recovery = useRef<HTMLButtonElement>(null);
  const summary = useRef<HTMLParagraphElement>(null);
  const blocked = unavailable(current);
  const pending = action.pending || refresh.pending;

  useEffect(() => {
    if (stale !== undefined) {
      recovery.current?.focus();
    } else if (reviewed) {
      summary.current?.focus();
    }
  }, [stale, reviewed, current]);

  const close = () => {
    if (!pending) {
      onClose();
    }
  };
  const confirm = async () => {
    if (pending || stale !== undefined || blocked !== undefined) {
      return;
    }
    const ok = await action.run(async () => {
      try {
        return await save(current);
      } catch (error) {
        if (error instanceof ApiError && error.problem.staleVersion === true) {
          setStale(error.message);
        }
        throw error;
      }
    });
    if (ok) {
      onClose();
    }
  };

  return (
    <Dialog title={title} open onClose={close} preventCancel={pending}>
      {stale === undefined ? (
        <p ref={summary} tabIndex={reviewed ? -1 : undefined}>
          {reviewed ? `${review(current)} ` : ''}
          {blocked ?? message(current)}
        </p>
      ) : null}
      <p role="alert">{refresh.error?.message ?? stale ?? action.error?.message}</p>
      <div className="dialog-actions">
        <button type="button" data-initial-focus onClick={close}>
          {stale === undefined && blocked !== undefined ? 'Close' : 'Cancel'}
        </button>
        {stale !== undefined ? (
          <PendingButton
            ref={recovery}
            type="button"
            pending={refresh.pending}
            pendingLabel="Refreshing…"
            onClick={() =>
              void refresh.run(async () => {
                setCurrent(await reload());
                action.clearError();
                setReviewed(true);
                setStale(undefined);
                return undefined;
              })
            }
          >
            {refreshLabel}
          </PendingButton>
        ) : blocked === undefined ? (
          <PendingButton
            type="button"
            className="danger"
            pending={action.pending}
            pendingLabel={pendingLabel}
            onClick={() => void confirm()}
          >
            {title}
          </PendingButton>
        ) : null}
      </div>
    </Dialog>
  );
}
