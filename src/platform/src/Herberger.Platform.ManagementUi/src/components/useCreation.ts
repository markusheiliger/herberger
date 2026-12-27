import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  isAccessDenial,
  isMutationAccessDenial,
  UnconfirmedMutation,
  withReadDeadline,
  type ManagementRead,
} from '../api/client';
import { useAction } from './useAction';

export function useCreation<TDraft extends Record<string, unknown>, TRecord, TCreated = TRecord>({
  path,
  draft,
  idField = 'creationId',
  lookup,
  onCreated,
  onRecovered,
  isDenied,
  conflictField,
  unavailable = 'The check is unavailable. Check your connection and try checking again.',
}: {
  path: string;
  draft: TDraft;
  idField?: string;
  lookup: (id: string, read: ManagementRead) => Promise<TRecord | undefined>;
  onCreated: (record: TCreated, draft: TDraft) => string;
  onRecovered: (record: TRecord, draft: TDraft) => string | undefined;
  isDenied?: () => boolean;
  conflictField?: keyof TDraft & string;
  unavailable?: string;
}) {
  const checking = useRef(false);
  const action = useAction({
    inlineErrors: (error) => (checking.current ? isAccessDenial(error) : isMutationAccessDenial(error)),
    isDenied,
    conflictField,
  });
  type Submission = { id: string; draft: TDraft };
  const [recovery, setRecovery] = useState<{
    submission: Submission;
    notFound: boolean;
    conflict: ApiError | undefined;
  } | null>(null);
  const [operation, setOperation] = useState<'submit' | 'check' | 'retry'>('submit');
  const denial = (operation === 'check' ? isAccessDenial(action.error) : isMutationAccessDenial(action.error))
    ? action.error
    : null;
  const lifetime = useRef<AbortController | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    lifetime.current = controller;
    return () => controller.abort();
  }, []);

  const check = async (submission: Submission, conflict?: ApiError) => {
    checking.current = true;
    const view = lifetime.current?.signal;
    if (!view || view.aborted || isDenied?.()) return;
    const record = await withReadDeadline(
      (read) => lookup(submission.id, read),
      new AbortController(),
      new Error('Checking the submission timed out.'),
      view,
    ).catch((error) => {
      if (view.aborted || isDenied?.() || (error instanceof ApiError && error.status === 404)) return undefined;
      setRecovery({ submission, notFound: false, conflict });
      if (isAccessDenial(error)) throw error;
      throw new UnconfirmedMutation(unavailable);
    });
    if (view.aborted || isDenied?.()) return;
    if (record === undefined) {
      if (conflict !== undefined) {
        setRecovery(null);
        throw conflict;
      }
      setRecovery({ submission, notFound: true, conflict });
      throw new UnconfirmedMutation('The submission was not found yet. Check again or retry the original submission.');
    }
    setRecovery(null);
    return onRecovered(record, submission.draft);
  };

  const send = async (submission: Submission, retrying: boolean) => {
    checking.current = false;
    let record: TCreated;
    try {
      ({ data: record } = await api<TCreated>(path, {
        method: 'POST',
        body: { ...submission.draft, [idField]: submission.id },
      }));
    } catch (error) {
      if (isDenied?.()) return;
      const conflict = retrying && error instanceof ApiError && error.status === 409 ? error : undefined;
      if (!(error instanceof UnconfirmedMutation) && conflict === undefined) {
        if (retrying && error instanceof ApiError && error.status === 400) setRecovery(null);
        throw error;
      }
      setRecovery({ submission, notFound: retrying, conflict });
      setOperation('check');
      return check(submission, conflict);
    }
    if (isDenied?.()) return;
    setRecovery(null);
    return onCreated(record, submission.draft);
  };

  return {
    ...action,
    denial,
    operation,
    unconfirmed: recovery !== null,
    canRetry: denial === null && recovery?.notFound === true,
    submit: () => {
      if (isDenied?.() || action.pending || denial !== null || recovery !== null) return;
      setOperation('submit');
      void action.run(() => send({ id: crypto.randomUUID(), draft }, false), { submitted: draft });
    },
    check: () => {
      if (isDenied?.() || action.pending || denial !== null || recovery === null) return;
      setOperation('check');
      void action.run(() => check(recovery.submission, recovery.conflict), {
        submitted: recovery.submission.draft,
        current: draft,
      });
    },
    retry: () => {
      if (isDenied?.() || action.pending || denial !== null || !recovery?.notFound) return;
      setOperation('retry');
      void action.run(() => send(recovery.submission, true), { submitted: recovery.submission.draft, current: draft });
    },
  };
}
