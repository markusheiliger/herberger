import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { api, ApiError, type Page } from '../api/client';
import type { EmailDelivery, MediaDeletion } from '../api/types';
import { useSession } from '../session';
import { useNotify } from './Notices';

type Operation = {
  id: string;
  label: string;
  unavailable?: string;
  confirmBy?: number;
  unconfirmed?: true;
  receiptMissing?: true;
} & (
  | { kind: 'media'; progress?: MediaDeletion; missing?: true; resourceId?: string }
  | { kind: 'email'; status: 'queued' | 'sent' | 'failed' | 'missing'; retryId?: string }
);

interface Tracking {
  operations: Operation[];
  submit: <T>(operation: Operation, send: () => Promise<T>, confirm: (result: T) => Operation) => Promise<void>;
}

const TrackingContext = createContext<Tracking | null>(null);

export function useBackgroundOperations() {
  const tracking = useContext(TrackingContext);
  if (tracking === null) throw new Error('Background operation tracking requires a signed-in administrator.');
  return tracking;
}

export function useMediaDeletions(reload: () => void) {
  const { operations, submit } = useBackgroundOperations();
  const deletions = operations.filter((operation) => operation.kind === 'media');
  const receipts = deletions
    .filter((op) => op.progress !== undefined)
    .map((op) => op.id)
    .join(',');
  const previousReceipts = useRef(receipts);
  useEffect(() => {
    const previous = new Set(previousReceipts.current.split(','));
    previousReceipts.current = receipts;
    if (receipts !== '' && receipts.split(',').some((id) => !previous.has(id))) reload();
  }, [receipts, reload]);
  return {
    submit,
    confirmed: (id: string) => deletions.some((op) => op.resourceId === id && op.progress !== undefined),
    blocked: (id: string) => deletions.some((op) => op.resourceId === id && !op.receiptMissing),
    retryId: (id: string) => deletions.find((op) => op.resourceId === id && op.receiptMissing)?.id,
  };
}

export function BackgroundOperations({ children }: { children: ReactNode }) {
  const { state } = useSession();
  // The tracker stays mounted across sign-in so the routed pages it wraps are not remounted.
  const storageKey = state.kind === 'signed-in' ? `herberger.management.operations.${state.me.id}` : null;
  return <OperationTracker storageKey={storageKey}>{children}</OperationTracker>;
}

const operationKey = ({ kind, id }: Operation) => `${kind}:${id}`;
const submissionKey = (operation: Operation) =>
  operation.kind === 'email' ? `${operationKey(operation)}:${operation.retryId}` : operationKey(operation);
const notifyAccepted = (notify: ReturnType<typeof useNotify>, operation: Operation) =>
  notify(
    'success',
    operation.kind === 'media'
      ? `${operation.label} was removed from coach access. Storage cleanup is queued.`
      : `The email to ${operation.label} is queued again.`,
  );
const isFinished = (operation: Operation) =>
  operation.kind === 'media'
    ? operation.missing === true || operation.progress?.status === 'completed'
    : operation.status !== 'queued';

function readOperations(storageKey: string | null): { operations: Operation[]; storageError: boolean } {
  if (storageKey === null) return { operations: [], storageError: false };
  try {
    const stored = sessionStorage.getItem(storageKey);
    const operations: Operation[] = stored === null ? [] : JSON.parse(stored);
    if (
      !Array.isArray(operations) ||
      operations.some(
        (op) =>
          typeof op.id !== 'string' ||
          typeof op.label !== 'string' ||
          (op.kind === 'media'
            ? op.progress
              ? !['pending', 'retrying', 'completed'].includes(op.progress.status)
              : typeof op.confirmBy !== 'number'
            : op.kind !== 'email' || !['queued', 'sent', 'failed', 'missing'].includes(op.status)),
      )
    ) {
      return { operations: [], storageError: true };
    }
    return { operations, storageError: false };
  } catch {
    return { operations: [], storageError: true };
  }
}

function OperationTracker({ children, storageKey }: { children: ReactNode; storageKey: string | null }) {
  const [state, setState] = useState(() => ({ storageKey, ...readOperations(storageKey) }));
  const current = useRef(state.operations);
  const activeKey = useRef<string | null>(null);
  const pending = useRef(new Map<string, () => void>());
  const notify = useNotify();
  if (state.storageKey !== storageKey) setState({ storageKey, ...readOperations(storageKey) });
  useEffect(() => {
    const submissions = pending.current;
    activeKey.current = storageKey;
    return () => {
      activeKey.current = null;
      submissions.forEach((settle) => settle());
    };
  }, [storageKey]);
  useEffect(() => {
    current.current = state.operations;
  }, [state.operations]);
  const save = useCallback(
    (operations: Operation[]) => {
      if (storageKey === null || storageKey !== activeKey.current) return;
      current.current = operations;
      try {
        sessionStorage.setItem(storageKey, JSON.stringify(operations));
        setState({ storageKey, operations, storageError: false });
      } catch {
        setState({ storageKey, operations, storageError: true });
      }
    },
    [storageKey],
  );
  const track = useCallback(
    (operation: Operation) => {
      if (storageKey === null || storageKey !== activeKey.current) return;
      const key = operationKey(operation);
      save(
        current.current.some((op) => operationKey(op) === key)
          ? current.current.map((op) => (operationKey(op) === key ? operation : op))
          : [...current.current, operation],
      );
      if (operation.confirmBy === undefined || operation.unconfirmed) {
        pending.current.get(submissionKey(operation))?.();
      }
    },
    [save, storageKey],
  );
  const dismiss = (operation: Operation) => {
    save(current.current.filter((op) => operationKey(op) !== operationKey(operation)));
  };
  const updateStatus = useCallback(
    (previous: Operation, next: Operation) => {
      if (storageKey !== activeKey.current || !current.current.includes(previous)) return false;
      track(next);
      return true;
    },
    [storageKey, track],
  );
  const submit: Tracking['submit'] = (operation, send, confirm) => {
    const previous = current.current.find((op) =>
      operation.kind === 'media'
        ? op.kind === 'media' && op.resourceId === operation.resourceId
        : op.kind === 'email' && op.id === operation.id,
    );
    const retrying = previous?.confirmBy !== undefined;
    if (
      (retrying && (!previous.receiptMissing || submissionKey(previous) !== submissionKey(operation))) ||
      (previous !== undefined && !retrying && !isFinished(previous)) ||
      (previous?.kind === 'media' && previous.progress !== undefined)
    ) {
      return Promise.resolve();
    }
    const draft = { ...operation, confirmBy: Math.max(Date.now() + 30_000, (previous?.confirmBy ?? 0) + 1) };
    const key = submissionKey(draft);
    track(draft);
    const findCurrentSubmission = () =>
      storageKey === activeKey.current
        ? current.current.find((op) => submissionKey(op) === key && op.confirmBy === draft.confirmBy)
        : undefined;

    // The initiating action ends on either a mutation response or a status update, whichever is authoritative first.
    return new Promise<void>((resolve, reject) => {
      pending.current.set(key, () => {
        pending.current.delete(key);
        resolve();
      });
      void (async () => {
        try {
          const result = await send();
          if (findCurrentSubmission() === undefined) return;
          track(confirm(result));
          notifyAccepted(notify, operation);
        } catch (error) {
          const tracked = findCurrentSubmission();
          if (tracked === undefined) return;
          const awaiting = pending.current.delete(key);
          if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
            if (retrying && [404, 409, 412].includes(error.status)) {
              // The original submission may have committed after the last receipt check.
              if (!tracked.unconfirmed) track({ ...tracked, unconfirmed: true });
            } else {
              dismiss(tracked);
            }
            if (awaiting) reject(error);
            else notify('error', error.message);
          } else {
            // Do not replace newer receipt information or interrupt an in-flight poll.
            if (!tracked.unconfirmed) track({ ...tracked, unconfirmed: true });
            if (awaiting)
              reject(
                new ApiError({
                  type: 'about:blank',
                  status: 0,
                  title: 'The Platform did not confirm the request. Check Background operations before trying again.',
                }),
              );
          }
        }
      })();
    });
  };

  return (
    <TrackingContext.Provider value={storageKey === null ? null : { operations: state.operations, submit }}>
      {children}
      {storageKey !== null && (state.operations.length > 0 || state.storageError) ? (
        <section className="notices" aria-label="Background operations">
          {state.storageError ? <p>Operation progress could not be saved or restored for this tab.</p> : null}
          <ul>
            {state.operations.map((operation) => (
              <li key={operationKey(operation)}>
                <OperationProgress operation={operation} update={updateStatus} />
                {isFinished(operation) ? (
                  <button
                    type="button"
                    onClick={() => dismiss(operation)}
                    aria-label={`Dismiss result for ${operation.label}`}
                  >
                    Dismiss
                  </button>
                ) : null}
              </li>
            ))}
          </ul>
        </section>
      ) : null}
    </TrackingContext.Provider>
  );
}

function OperationProgress({
  operation,
  update,
}: {
  operation: Operation;
  update: (previous: Operation, next: Operation) => boolean;
}) {
  const notify = useNotify();
  useEffect(() => {
    if (isFinished(operation)) return;
    let stopped = false;
    const { id, label } = operation;
    const check = async () => {
      try {
        const options = { signal: AbortSignal.timeout(5000) };
        if (operation.kind === 'media') {
          const { data } = await api<MediaDeletion>(`/media-deletions/${encodeURIComponent(id)}`, options);
          if (stopped) return;
          const next = { ...operation, progress: data };
          delete next.unavailable;
          delete next.confirmBy;
          delete next.unconfirmed;
          delete next.receiptMissing;
          if (!update(operation, next)) return;
          if (data.status === 'completed') {
            notify('success', `${label}: storage cleanup complete.`);
          } else if (data.status === 'retrying' && operation.progress?.status !== 'retrying') {
            notify(
              'error',
              `${label}: storage cleanup failed and will retry automatically. If this persists, tell the Platform operator.`,
            );
          } else if (operation.confirmBy !== undefined) {
            notifyAccepted(notify, operation);
          }
        } else {
          const delivery = encodeURIComponent(id);
          const status =
            operation.retryId === undefined
              ? ((await api<Page<EmailDelivery>>(`/email-deliveries?deliveryId=${delivery}&limit=1`, options)).data
                  .items[0]?.status ?? 'missing')
              : (await api<{ status: string }>(`/email-deliveries/${delivery}/retries/${operation.retryId}`, options))
                  .data.status;
          if (stopped) return;
          if (status !== 'queued' && status !== 'sent' && status !== 'failed' && status !== 'missing') {
            throw new Error('Unexpected email delivery status.');
          }
          const next: Operation = { ...operation, status };
          delete next.unavailable;
          delete next.confirmBy;
          delete next.unconfirmed;
          delete next.receiptMissing;
          if (!update(operation, next)) return;
          if (status === 'sent') {
            notify('success', `The email to ${label} was sent.`);
          } else if (status === 'failed') {
            notify('error', `The email to ${label} failed again. Check the last error before retrying.`);
          } else if (status === 'missing') {
            notify('error', `The email to ${label} is no longer listed. Check the delivery list.`);
          } else if (operation.confirmBy !== undefined) {
            notifyAccepted(notify, operation);
          }
        }
      } catch (error) {
        if (stopped) return;
        const missing = error instanceof ApiError && error.status === 404;
        if (operation.confirmBy !== undefined) {
          if (operation.unconfirmed || Date.now() >= operation.confirmBy) {
            const unavailable = missing
              ? 'No receipt was found. You can retry the original submission. This tab will keep checking automatically.'
              : 'The receipt check is unavailable. This tab will keep checking automatically.';
            const next: Operation = { ...operation, unconfirmed: true, unavailable };
            if (missing) next.receiptMissing = true;
            else delete next.receiptMissing;
            if (
              update(operation, next) &&
              operation.unavailable !== unavailable &&
              (!operation.unconfirmed || missing)
            ) {
              notify(
                'error',
                `${label}: ${missing ? unavailable : 'The Platform has not confirmed the request. Check Background operations before trying again.'}`,
              );
            }
            return;
          }
          if (missing) {
            const next = { ...operation };
            delete next.unavailable;
            update(operation, next);
            return;
          }
        }
        if (operation.kind === 'media') {
          const unavailable = missing
            ? 'Cleanup status could not be found. Ask the Platform operator to check media cleanup.'
            : 'Cleanup status is unavailable. It will be checked again automatically.';
          const next = { ...operation, unavailable };
          if (missing) next.missing = true;
          else delete next.missing;
          if (update(operation, next) && operation.unavailable !== unavailable)
            notify('error', `${label}: ${unavailable}`);
        } else {
          const unavailable = missing
            ? 'No longer listed. Check the delivery list.'
            : 'Delivery status is unavailable. It will be checked again automatically.';
          if (
            update(operation, { ...operation, status: missing ? 'missing' : operation.status, unavailable }) &&
            operation.unavailable !== unavailable
          ) {
            notify('error', `Email to ${label}: ${unavailable}`);
          }
        }
      }
    };
    const timer = setTimeout(() => void check(), operation.unconfirmed ? 5000 : 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [operation, update, notify]);

  if (operation.confirmBy !== undefined) {
    return (
      <p>
        {operation.label}: {operation.unavailable ?? 'Checking whether the Platform accepted the request.'}
      </p>
    );
  }
  if (operation.kind === 'email') {
    const statuses = {
      queued: 'Queued for delivery.',
      sent: 'Sent.',
      failed: 'Delivery failed again. Check the last error before retrying.',
      missing: 'No longer listed. Check the delivery list.',
    };
    return (
      <p>
        Email to {operation.label}: {operation.unavailable ?? statuses[operation.status]}
      </p>
    );
  }

  const { progress } = operation;
  const removed = progress === undefined ? 0 : progress.totalObjects - progress.remainingObjects;
  const retry = progress?.status === 'retrying' ? ' Retrying after a storage error.' : '';
  return (
    <p>
      {operation.label}:{' '}
      {operation.unavailable ??
        (progress === undefined
          ? 'Checking storage cleanup.'
          : progress.status === 'completed'
            ? 'Storage cleanup complete.'
            : progress.discovering
              ? `Finding related files. ${removed} stored files removed so far.${retry}`
              : `${removed} of ${progress.totalObjects} stored files removed.${retry}`)}
    </p>
  );
}
