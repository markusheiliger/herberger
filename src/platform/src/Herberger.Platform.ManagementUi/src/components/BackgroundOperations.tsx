import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { api, ApiError, type Page } from '../api/client';
import type { EmailDelivery, MediaDeletion } from '../api/types';
import { useSession } from '../session';
import { useNotify } from './Notices';

type Operation = { id: string; label: string; unavailable?: string } & (
  | { kind: 'media'; progress: MediaDeletion; missing?: true }
  | { kind: 'email'; status: 'queued' | 'sent' | 'failed' | 'missing' }
);

interface Tracking {
  operations: Operation[];
  track: (operation: Operation) => void;
}

const TrackingContext = createContext<Tracking | null>(null);

export function useBackgroundOperations() {
  const tracking = useContext(TrackingContext);
  if (tracking === null) throw new Error('Background operation tracking requires a signed-in administrator.');
  return tracking;
}

export function BackgroundOperations({ children }: { children: ReactNode }) {
  const { state } = useSession();
  // The tracker stays mounted across sign-in so the routed pages it wraps are not remounted.
  const storageKey = state.kind === 'signed-in' ? `herberger.management.operations.${state.me.id}` : null;
  return <OperationTracker storageKey={storageKey}>{children}</OperationTracker>;
}

const operationKey = ({ kind, id }: Operation) => `${kind}:${id}`;
const isFinished = (operation: Operation) =>
  operation.kind === 'media'
    ? operation.missing === true || operation.progress.status === 'completed'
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
            ? !op.progress || !['pending', 'retrying', 'completed'].includes(op.progress.status)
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
  if (state.storageKey !== storageKey) setState({ storageKey, ...readOperations(storageKey) });
  useEffect(() => {
    current.current = state.operations;
  }, [state.operations]);
  const save = useCallback(
    (operations: Operation[]) => {
      if (storageKey === null) return;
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
      const key = operationKey(operation);
      save(
        current.current.some((op) => operationKey(op) === key)
          ? current.current.map((op) => (operationKey(op) === key ? operation : op))
          : [...current.current, operation],
      );
    },
    [save],
  );
  const dismiss = (operation: Operation) => {
    save(current.current.filter((op) => operationKey(op) !== operationKey(operation)));
  };

  return (
    <TrackingContext.Provider value={storageKey === null ? null : { operations: state.operations, track }}>
      {children}
      {storageKey !== null && (state.operations.length > 0 || state.storageError) ? (
        <section className="notices" aria-label="Background operations">
          {state.storageError ? <p>Operation progress could not be saved or restored for this tab.</p> : null}
          <ul>
            {state.operations.map((operation) => (
              <li key={operationKey(operation)}>
                <OperationProgress operation={operation} update={track} />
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

function OperationProgress({ operation, update }: { operation: Operation; update: Tracking['track'] }) {
  const notify = useNotify();
  useEffect(() => {
    if (isFinished(operation)) return;
    let stopped = false;
    const { id, label } = operation;
    const check = async () => {
      try {
        if (operation.kind === 'media') {
          const { data } = await api<MediaDeletion>(`/media-deletions/${encodeURIComponent(id)}`);
          if (stopped) return;
          const next = { ...operation, progress: data };
          delete next.unavailable;
          update(next);
          if (data.status === 'completed') {
            notify('success', `${label}: storage cleanup complete.`);
          } else if (data.status === 'retrying' && operation.progress.status !== 'retrying') {
            notify(
              'error',
              `${label}: storage cleanup failed and will retry automatically. If this persists, tell the Platform operator.`,
            );
          }
        } else {
          const { data } = await api<Page<EmailDelivery>>(
            `/email-deliveries?deliveryId=${encodeURIComponent(id)}&limit=1`,
          );
          if (stopped) return;
          const latest = data.items[0];
          const status = latest?.status ?? 'missing';
          if (status !== 'queued' && status !== 'sent' && status !== 'failed' && status !== 'missing') {
            throw new Error('Unexpected email delivery status.');
          }
          const next: Operation = { ...operation, status };
          delete next.unavailable;
          update(next);
          if (status === 'sent') {
            notify('success', `The email to ${label} was sent.`);
          } else if (status === 'failed') {
            notify('error', `The email to ${label} failed again. Check the last error before retrying.`);
          } else if (status === 'missing') {
            notify('error', `The email to ${label} is no longer listed. Check the delivery list.`);
          }
        }
      } catch (error) {
        if (stopped) return;
        if (operation.kind === 'media') {
          const missing = error instanceof ApiError && error.status === 404;
          const unavailable = missing
            ? 'Cleanup status could not be found. Ask the Platform operator to check media cleanup.'
            : 'Cleanup status is unavailable. It will be checked again automatically.';
          const next = { ...operation, unavailable };
          if (missing) next.missing = true;
          else delete next.missing;
          update(next);
          if (operation.unavailable !== unavailable) notify('error', `${label}: ${unavailable}`);
        } else {
          const unavailable = 'Delivery status is unavailable. It will be checked again automatically.';
          update({ ...operation, unavailable });
          if (operation.unavailable !== unavailable) {
            notify('error', `Couldn’t check delivery to ${label}. The status will be checked again automatically.`);
          }
        }
      }
    };
    const timer = setTimeout(() => void check(), 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
    };
  }, [operation, update, notify]);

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
  return (
    <p>
      {operation.label}:{' '}
      {operation.unavailable ??
        (progress.status === 'completed'
          ? 'Storage cleanup complete.'
          : `${progress.totalObjects - progress.remainingObjects} of ${progress.totalObjects} stored files removed.${
              progress.status === 'retrying' ? ' Retrying after a storage error.' : ''
            }`)}
    </p>
  );
}
