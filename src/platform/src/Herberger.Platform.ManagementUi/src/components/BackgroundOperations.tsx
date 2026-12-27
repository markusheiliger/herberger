import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import {
  ApiError,
  isAccessDenial,
  isMutationAccessDenial,
  withReadDeadline,
  type ManagementRead,
  type Page,
} from '../api/client';
import type { EmailDelivery, ManagedAnalysis, ManagedVideo, MediaDeletion } from '../api/types';
import { useSession } from '../session';
import { AccessDeniedNotice } from './AccessDeniedNotice';
import { FeedbackRegion, ModalFeedback, useNotify } from './Notices';

type Operation = {
  id: string;
  label: string;
  unavailable?: string;
  denial?: ApiError;
  confirmBy?: number;
  unconfirmed?: true;
  receiptMissing?: true;
  retryTarget?: RetryTarget;
  source?: RetryTarget['kind'];
  targetUnavailable?: true;
} & (
  | { kind: 'media'; progress?: MediaDeletion; missing?: true; resourceId?: string }
  | { kind: 'email'; status: 'queued' | 'sent' | 'failed' | 'missing'; retryId?: string }
);

type RetryTarget = { kind: 'video' } | { kind: 'artifact'; analysisId: string } | { kind: 'delivery' };

interface Tracking {
  operations: Operation[];
  denyList: (source: RetryTarget['kind'], error: ApiError) => void;
  submit: <T>(
    operation: Operation,
    send: () => Promise<T>,
    confirm: (result: T) => Operation,
    retryTarget: RetryTarget,
    resubmission?: boolean,
  ) => Promise<void>;
}

const TrackingContext = createContext<Tracking | null>(null);

export function useBackgroundOperations() {
  const tracking = useContext(TrackingContext);
  if (tracking === null) throw new Error('Background operation tracking requires a signed-in administrator.');
  return tracking;
}

export function useOperationListDenial(source: RetryTarget['kind']) {
  const { denyList } = useBackgroundOperations();
  return useCallback((error: ApiError) => denyList(source, error), [denyList, source]);
}

export function useMediaDeletions(reload: () => void) {
  const { operations, submit } = useBackgroundOperations();
  const deletions = operations.filter((operation) => operation.kind === 'media');
  const receipts = deletions
    .flatMap((op) =>
      op.progress !== undefined || op.targetUnavailable
        ? [op.id]
        : op.retryTarget && op.receiptMissing
          ? [`${op.id}:checked`]
          : [],
    )
    .join(',');
  const previousReceipts = useRef(receipts);
  useEffect(() => {
    const previous = new Set(previousReceipts.current.split(','));
    previousReceipts.current = receipts;
    if (receipts !== '' && receipts.split(',').some((id) => !previous.has(id))) reload();
  }, [receipts, reload]);
  return {
    submit,
    hidden: (id: string) =>
      deletions.some((op) => op.resourceId === id && (op.progress !== undefined || op.targetUnavailable)),
    blocked: (id: string) => deletions.some((op) => op.resourceId === id && !op.receiptMissing),
    retryId: (id: string) => deletions.find((op) => op.resourceId === id && op.receiptMissing)?.id,
  };
}

export function BackgroundOperations({ children }: { children: ReactNode }) {
  const { state, noticeScope } = useSession();
  // The tracker stays mounted across sign-in so the routed pages it wraps are not remounted.
  const storageKey = state.kind === 'signed-in' ? `herberger.management.operations.${state.me.id}` : null;
  return (
    <OperationTracker storageKey={storageKey} sessionScope={noticeScope}>
      {children}
    </OperationTracker>
  );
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
  operation.targetUnavailable ||
  (operation.kind === 'media'
    ? operation.missing === true || operation.progress?.status === 'completed'
    : operation.status !== 'queued');

const targetUnavailableMessage = (operation: Operation) =>
  operation.kind === 'media'
    ? 'No receipt was found and the item is no longer listed. Check the refreshed list.'
    : 'No receipt was found and this delivery is no longer retryable. Check the refreshed delivery list.';

const isNotFound = (error: unknown) => error instanceof ApiError && error.status === 404;

function pausedOnDenial(operation: Operation, denial: ApiError): Operation {
  const next: Operation = { ...operation, denial };
  delete next.unavailable;
  delete next.receiptMissing;
  if (next.confirmBy !== undefined) next.unconfirmed = true;
  return next;
}

class TargetUnavailable extends Error {}

async function targetIsRetryable(operation: Operation, target: RetryTarget, read: ManagementRead) {
  const resourceId = operation.kind === 'media' ? operation.resourceId : undefined;
  const id = encodeURIComponent(operation.kind === 'media' ? (resourceId ?? '') : operation.id);
  try {
    switch (target.kind) {
      case 'video': {
        const { data } = await read<Page<ManagedVideo>>(`/videos?videoId=${id}&limit=1`);
        return data.items.some((video) => video.id === resourceId);
      }
      case 'artifact': {
        const { data } = await read<ManagedAnalysis>(`/analyses/${encodeURIComponent(target.analysisId)}`);
        return data.artifacts.some((artifact) => artifact.id === resourceId);
      }
      case 'delivery': {
        const { data } = await read<Page<EmailDelivery>>(`/email-deliveries?deliveryId=${id}&limit=1`);
        return data.items.some((delivery) => delivery.id === operation.id && delivery.status === 'failed');
      }
    }
  } catch (error) {
    if (isNotFound(error)) return false;
    throw error;
  }
}

type RestoreError = 'unavailable' | 'invalid';

function readOperations(storageKey: string | null): { operations: Operation[]; restoreError: RestoreError | null } {
  if (storageKey === null) return { operations: [], restoreError: null };
  let stored: string | null;
  try {
    stored = sessionStorage.getItem(storageKey);
  } catch {
    return { operations: [], restoreError: 'unavailable' };
  }
  let operations: Operation[];
  try {
    operations = stored === null ? [] : JSON.parse(stored);
  } catch {
    return { operations: [], restoreError: 'invalid' };
  }
  if (
    !Array.isArray(operations) ||
    operations.some(
      (op) =>
        op === null ||
        typeof op.id !== 'string' ||
        typeof op.label !== 'string' ||
        (op.kind === 'media'
          ? op.progress !== undefined
            ? op.progress === null ||
              !['pending', 'retrying', 'completed'].includes(op.progress.status) ||
              !Number.isInteger(op.progress.totalObjects) ||
              !Number.isInteger(op.progress.remainingObjects) ||
              (op.progress.discovering !== undefined && typeof op.progress.discovering !== 'boolean')
            : op.targetUnavailable !== true && typeof op.confirmBy !== 'number'
          : op.kind !== 'email' || !['queued', 'sent', 'failed', 'missing'].includes(op.status)),
    )
  ) {
    return { operations: [], restoreError: 'invalid' };
  }
  return { operations, restoreError: null };
}

function trackingWarning(restoreError: RestoreError | null, saveFailed: boolean) {
  if (restoreError === null && !saveFailed) return null;
  const restore =
    restoreError === 'unavailable'
      ? 'This tab could not read saved Background operations progress.'
      : restoreError === 'invalid'
        ? 'This tab could not restore saved Background operations progress. The saved entries are invalid.'
        : '';
  const save = saveFailed
    ? 'This tab could not save Background operations progress. Any progress shown below is still available in this tab, but it may be missing or out of date after a reload.'
    : '';
  return [restore, save, mediaAndDeliveryGuidance].filter(Boolean).join(' ');
}

const mediaAndDeliveryGuidance =
  'Check Media or Processing to see whether a video or artifact is still listed, or Email deliveries for delivery status. Ask the Platform operator to verify cleanup or an outcome you can’t confirm. Losing tracking does not mean the action failed. Do not resubmit just because tracking is missing.';

function OperationTracker({
  children,
  storageKey,
  sessionScope,
}: {
  children: ReactNode;
  storageKey: string | null;
  sessionScope: AbortSignal | null;
}) {
  const [state, setState] = useState(() => ({ storageKey, ...readOperations(storageKey), saveFailed: false }));
  const current = useRef(state.operations);
  const activeScope = useRef<AbortSignal | null>(null);
  const pending = useRef(new Map<string, () => void>());
  const notify = useNotify(undefined, 'page');
  if (state.storageKey !== storageKey) setState({ storageKey, ...readOperations(storageKey), saveFailed: false });
  useEffect(() => {
    const submissions = pending.current;
    activeScope.current = sessionScope;
    return () => {
      activeScope.current = null;
      submissions.forEach((settle) => settle());
    };
  }, [sessionScope]);
  useEffect(() => {
    current.current = state.operations;
  }, [state.operations]);
  const isCurrentSession = useCallback(
    () => sessionScope !== null && !sessionScope.aborted && sessionScope === activeScope.current,
    [sessionScope],
  );
  const save = useCallback(
    (operations: Operation[]) => {
      if (storageKey === null || !isCurrentSession()) return;
      current.current = operations;
      try {
        sessionStorage.setItem(
          storageKey,
          JSON.stringify(
            operations.map((operation) => {
              // A new authorized session can check the same receipt without resubmitting it.
              const stored = { ...operation };
              delete stored.denial;
              return stored;
            }),
          ),
        );
        setState((previous) => ({ ...previous, operations, saveFailed: false }));
      } catch {
        setState((previous) => ({ ...previous, operations, saveFailed: true }));
      }
    },
    [isCurrentSession, storageKey],
  );
  const track = useCallback(
    (operation: Operation) => {
      if (!isCurrentSession()) return;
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
    [isCurrentSession, save],
  );
  const denyList: Tracking['denyList'] = useCallback(
    (source, error) => {
      for (const operation of current.current) {
        const origin = operation.source ?? operation.retryTarget?.kind;
        if (origin === source || (origin === undefined && (operation.kind === 'email') === (source === 'delivery'))) {
          track(pausedOnDenial(operation, error));
        }
      }
    },
    [track],
  );
  const dismiss = (operation: Operation) => {
    save(current.current.filter((op) => operationKey(op) !== operationKey(operation)));
  };
  const dismissResult = (operation: Operation, button: HTMLButtonElement) => {
    if (document.activeElement === button) {
      const controls = Array.from(button.closest('ul')?.querySelectorAll<HTMLButtonElement>('li > button') ?? []);
      const index = controls.indexOf(button);
      (controls[index + 1] ?? controls[index - 1] ?? document.getElementById('page-title'))?.focus();
    }
    dismiss(operation);
  };
  const updateStatus = useCallback(
    (previous: Operation, next: Operation) => {
      if (!isCurrentSession() || !current.current.includes(previous)) return false;
      track(next);
      return true;
    },
    [isCurrentSession, track],
  );
  const submit: Tracking['submit'] = (operation, send, confirm, retryTarget, resubmission = false) => {
    if (!isCurrentSession()) return Promise.resolve();
    const previous = current.current.find((op) =>
      operation.kind === 'media'
        ? op.kind === 'media' && op.resourceId === operation.resourceId
        : op.kind === 'email' && op.id === operation.id,
    );
    const retrying = previous?.confirmBy !== undefined;
    if (
      previous?.denial ||
      ((retrying || resubmission) &&
        (!previous?.receiptMissing || submissionKey(previous) !== submissionKey(operation))) ||
      (previous !== undefined && !retrying && !isFinished(previous)) ||
      previous?.targetUnavailable ||
      (previous?.kind === 'media' && previous.progress !== undefined)
    ) {
      return Promise.resolve();
    }
    const source = retryTarget.kind;
    const draft = { ...operation, source, confirmBy: Math.max(Date.now() + 30_000, (previous?.confirmBy ?? 0) + 1) };
    const key = submissionKey(draft);
    track(draft);
    const findCurrentSubmission = () =>
      isCurrentSession()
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
          const tracked = findCurrentSubmission();
          if (tracked === undefined) return;
          const confirmed = confirm(result);
          track({ ...confirmed, source, ...(tracked.denial !== undefined && { denial: tracked.denial }) });
          if (tracked.denial === undefined) notifyAccepted(notify, operation);
        } catch (error) {
          const tracked = findCurrentSubmission();
          if (tracked === undefined || tracked.denial !== undefined) return;
          if (retrying && isMutationAccessDenial(error)) {
            // Denial of the resubmission says nothing about whether the original committed.
            track(pausedOnDenial(tracked, error));
            return;
          }
          if (retrying && error instanceof ApiError && [404, 409, 412].includes(error.status)) {
            track({ ...tracked, retryTarget });
            return;
          }
          const awaiting = pending.current.delete(key);
          if (error instanceof ApiError && error.status >= 400 && error.status < 500) {
            if (retrying) {
              if (!tracked.unconfirmed) track({ ...tracked, unconfirmed: true });
              const rejection = new ApiError({
                type: 'about:blank',
                status: error.status,
                title: isAccessDenial(error)
                  ? `${error.message} This tab will keep checking whether the Platform accepted the original request.`
                  : 'The Platform rejected the resubmission. This tab will keep checking whether it accepted the original request.',
              });
              if (awaiting) reject(rejection);
              else notify('error', rejection.message);
            } else {
              dismiss(tracked);
              if (awaiting) reject(error);
              else notify('error', error.message);
            }
          } else {
            // Do not replace newer receipt information or interrupt an in-flight poll.
            if (!tracked.unconfirmed) track({ ...tracked, unconfirmed: true });
            if (awaiting)
              reject(
                error instanceof ApiError && error.status !== 0
                  ? error
                  : new ApiError({
                      type: 'about:blank',
                      status: 0,
                      title:
                        'The Platform did not confirm the request. Check Background operations before trying again.',
                    }),
              );
          }
        }
      })();
    });
  };

  const warning = trackingWarning(state.restoreError, state.saveFailed);
  const reportable = storageKey === null ? [] : state.operations.filter((operation) => operation.denial === undefined);
  const feedback = (error: boolean, finished: boolean) =>
    reportable
      .filter((operation) => operationFailed(operation) === error && Boolean(isFinished(operation)) === finished)
      .map((operation) => ({
        key: operationKey(operation),
        message: isRetryingCleanup(operation)
          ? `${operation.label}: ${cleanupRetryGuidance}`
          : operationMessage(operation),
      }));
  const restoreWarning = trackingWarning(state.restoreError, false);
  const saveWarning = trackingWarning(null, state.saveFailed);
  return (
    <TrackingContext.Provider value={storageKey === null ? null : { operations: state.operations, submit, denyList }}>
      {children}
      <ModalFeedback>
        <FeedbackRegion results={feedback(false, true)}>
          {feedback(false, false).map(({ key, message }) => (
            <p key={key}>{message}</p>
          ))}
          {reportable.filter(isRetryingCleanup).map((operation) => (
            <p key={operationKey(operation)}>
              {operation.label}: {cleanupProgress(operation.progress)}
            </p>
          ))}
        </FeedbackRegion>
        <FeedbackRegion error results={feedback(true, true)} />
        <FeedbackRegion
          error
          showRetained
          results={[
            ...(restoreWarning === null ? [] : [{ key: 'storage-restore', message: restoreWarning }]),
            ...(saveWarning === null ? [] : [{ key: 'storage-save', message: saveWarning }]),
            ...feedback(true, false),
          ]}
        />
      </ModalFeedback>
      <div className="visually-hidden" data-testid="background-progress" aria-live="polite">
        {storageKey !== null &&
          state.operations.map((operation) => {
            const message = progressAnnouncement(operation);
            return message === undefined ? null : <span key={operationKey(operation)}>{message}</span>;
          })}
      </div>
      {storageKey !== null && (state.operations.length > 0 || warning !== null) ? (
        <section className="notices" aria-label="Background operations">
          {warning !== null ? (
            <p role="alert" className="notice notice-error">
              {warning}
            </p>
          ) : null}
          <ul>
            {state.operations.map((operation) => (
              <li key={operationKey(operation)}>
                <OperationProgress operation={operation} update={updateStatus} />
                {operation.denial === undefined && isFinished(operation) ? (
                  <button
                    type="button"
                    onClick={(event) => dismissResult(operation, event.currentTarget)}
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

function receiptProgress(operation: Operation) {
  return operation.retryTarget
    ? 'Checking the original receipt and the current item.'
    : 'Checking whether the Platform accepted the request.';
}

function cleanupProgress(progress: MediaDeletion | undefined) {
  if (progress === undefined) return 'Checking storage cleanup.';
  if (progress.status === 'completed') return 'Storage cleanup complete.';
  const removed = progress.totalObjects - progress.remainingObjects;
  return progress.discovering
    ? `Finding related files. ${removed} stored files removed so far.`
    : `${removed} of ${progress.totalObjects} stored files removed.`;
}

const cleanupRetryGuidance = 'Retrying after a storage error. If this persists, tell the Platform operator.';

function isRetryingCleanup(operation: Operation): operation is Extract<Operation, { kind: 'media' }> {
  return operation.kind === 'media' && operation.progress?.status === 'retrying' && operation.unavailable === undefined;
}

function progressAnnouncement(operation: Operation) {
  // Errors and final results already have their own live notices.
  if (isFinished(operation) || operation.denial !== undefined || operation.unavailable !== undefined) return;
  if (operation.confirmBy !== undefined) return `${operation.label}: ${receiptProgress(operation)}`;
  if (operation.kind === 'media') return `${operation.label}: ${cleanupProgress(operation.progress)}`;
}

function operationFailed(operation: Operation) {
  return (
    operation.unavailable !== undefined ||
    operation.targetUnavailable === true ||
    (operation.kind === 'media'
      ? operation.progress?.status === 'retrying'
      : operation.status === 'failed' || operation.status === 'missing')
  );
}

function operationMessage(operation: Operation) {
  if (operation.targetUnavailable) return `${operation.label}: ${targetUnavailableMessage(operation)}`;
  if (operation.confirmBy !== undefined) {
    return `${operation.label}: ${operation.unavailable ?? receiptProgress(operation)}`;
  }
  if (operation.kind === 'email') {
    const statuses = {
      queued: 'Queued for delivery.',
      sent: 'Sent.',
      failed: 'Delivery failed again. Check the last error before retrying.',
      missing: 'No longer listed. Check the delivery list.',
    };
    return `Email to ${operation.label}: ${operation.unavailable ?? statuses[operation.status]}`;
  }
  const { progress } = operation;
  const retry = progress?.status === 'retrying' ? ` ${cleanupRetryGuidance}` : '';
  return `${operation.label}: ${operation.unavailable ?? `${cleanupProgress(progress)}${retry}`}`;
}

function OperationProgress({
  operation,
  update,
}: {
  operation: Operation;
  update: (previous: Operation, next: Operation) => boolean;
}) {
  const notify = useNotify(undefined, 'page');
  useEffect(() => {
    if (isFinished(operation) || operation.denial !== undefined) return;
    let stopped = false;
    const controller = new AbortController();
    const { id, label } = operation;
    const pauseOnDenial = (error: unknown) => {
      if (!isAccessDenial(error)) return false;
      update(operation, pausedOnDenial(operation, error));
      return true;
    };
    const lookup = <T,>(receipt: (read: ManagementRead) => Promise<T>) =>
      withReadDeadline(
        async (read) => {
          try {
            return await receipt(read);
          } catch (error) {
            if (!isNotFound(error) || operation.confirmBy === undefined || !operation.retryTarget) throw error;
            if (await targetIsRetryable(operation, operation.retryTarget, read)) throw error;
            // The original submission could have committed between the receipt and target reads.
            try {
              return await receipt(read);
            } catch (error) {
              if (isNotFound(error)) throw new TargetUnavailable(targetUnavailableMessage(operation));
              throw error;
            }
          }
        },
        controller,
        new Error('Checking the operation timed out.'),
      );
    const check = async () => {
      try {
        if (operation.kind === 'media') {
          const { data } = await lookup((read) => read<MediaDeletion>(`/media-deletions/${encodeURIComponent(id)}`));
          if (stopped) return;
          const next = { ...operation, progress: data };
          delete next.unavailable;
          delete next.confirmBy;
          delete next.unconfirmed;
          delete next.receiptMissing;
          delete next.retryTarget;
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
          const status = await lookup(async (read) =>
            operation.retryId === undefined
              ? ((await read<Page<EmailDelivery>>(`/email-deliveries?deliveryId=${delivery}&limit=1`)).data.items[0]
                  ?.status ?? 'missing')
              : (await read<{ status: string }>(`/email-deliveries/${delivery}/retries/${operation.retryId}`)).data
                  .status,
          );
          if (stopped) return;
          if (status !== 'queued' && status !== 'sent' && status !== 'failed' && status !== 'missing') {
            throw new Error('Unexpected email delivery status.');
          }
          const next: Operation = { ...operation, status };
          delete next.unavailable;
          delete next.confirmBy;
          delete next.unconfirmed;
          delete next.receiptMissing;
          delete next.retryTarget;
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
        if (stopped || pauseOnDenial(error)) return;
        const missing = isNotFound(error);
        if (operation.confirmBy !== undefined) {
          if (error instanceof TargetUnavailable) {
            const next: Operation = { ...operation, targetUnavailable: true };
            delete next.confirmBy;
            delete next.unconfirmed;
            delete next.receiptMissing;
            delete next.retryTarget;
            delete next.unavailable;
            if (update(operation, next)) notify('error', `${label}: ${error.message}`);
            return;
          }
          if (operation.retryTarget || operation.unconfirmed || Date.now() >= operation.confirmBy) {
            const retryWithdrawn = !missing && operation.receiptMissing === true;
            const unavailable = missing
              ? 'No receipt was found. You can retry the original submission. This tab will keep checking automatically.'
              : operation.kind === 'media' || retryWithdrawn
                ? `The receipt check is unavailable. The original ${operation.kind === 'media' ? 'deletion' : 'email retry'} is still unconfirmed. This tab will keep checking automatically.`
                : operation.retryTarget
                  ? 'The retry could not be reconciled. This tab will keep checking automatically.'
                  : 'The receipt check is unavailable. This tab will keep checking automatically.';
            const next: Operation = { ...operation, unconfirmed: true, unavailable };
            if (missing) next.receiptMissing = true;
            else delete next.receiptMissing;
            if (
              update(operation, next) &&
              operation.unavailable !== unavailable &&
              (!operation.unconfirmed || missing || retryWithdrawn)
            ) {
              notify(
                'error',
                `${label}: ${missing || operation.retryTarget || retryWithdrawn ? unavailable : 'The Platform has not confirmed the request. Check Background operations before trying again.'}`,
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
    const timer = setTimeout(() => void check(), operation.unconfirmed ? 5000 : operation.retryTarget ? 0 : 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
      controller.abort();
    };
  }, [operation, update, notify]);

  if (operation.denial !== undefined) {
    const confirmed = operation.confirmBy === undefined;
    const context =
      operation.kind === 'media'
        ? confirmed
          ? 'The Platform accepted the deletion, but storage cleanup status could not be checked.'
          : 'It is not known whether the Platform accepted the original deletion request.'
        : confirmed
          ? 'The Platform accepted the email retry, but delivery status could not be checked.'
          : 'It is not known whether the Platform accepted the original email retry request.';
    const resource =
      operation.kind === 'media'
        ? confirmed
          ? 'storage cleanup status'
          : 'the deletion receipt'
        : 'email retry status';
    return <AccessDeniedNotice error={operation.denial} resource={resource} context={context} />;
  }
  return <p>{operationMessage(operation)}</p>;
}
