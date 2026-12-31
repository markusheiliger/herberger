import { useState } from 'react';
import { api, ApiError, isUnconfirmed } from '../api/client';
import { useAction } from '../components/useAction';

type Submission<Draft> = { id: string; draft: Draft };
type Recovery<Draft> = { submission: Submission<Draft>; kind: 'missing' | 'unavailable' };

/** Reconciles an uncertain creation with its exact ID, without replaying it. */
export function useCreation<Record, Draft extends object>(
  createPath: string,
  recordPath: string,
  completed: (record: Record, draft: Draft) => string,
) {
  const action = useAction();
  const [recovery, setRecovery] = useState<Recovery<Draft> | null>(null);
  const [checked, setChecked] = useState(false);

  const accept = (record: Record, submission: Submission<Draft>) => {
    setRecovery(null);
    return completed(record, submission.draft);
  };

  const check = async (submission: Submission<Draft>) => {
    setChecked(true);
    try {
      const { data } = await api<Record>(`${recordPath}/${submission.id}`, { timeoutMs: 5_000 });
      return accept(data, submission);
    } catch (error) {
      const missing = error instanceof ApiError && error.status === 404;
      setRecovery({ submission, kind: missing ? 'missing' : 'unavailable' });
      throw new ApiError(
        {
          type: 'about:blank',
          title: 'Creation status was not confirmed.',
          status: 0,
          detail: missing ? 'The record was not found.' : 'The record could not be checked.',
        },
        { cause: error },
      );
    }
  };

  const send = (submission: Submission<Draft>, retry: boolean) =>
    action.run(async () => {
      setChecked(retry);
      try {
        const { data } = await api<Record>(createPath, {
          method: 'POST',
          body: { ...submission.draft, creationId: submission.id },
        });
        return accept(data, submission);
      } catch (error) {
        if (isUnconfirmed(error) || (retry && error instanceof ApiError && error.status === 409)) {
          return check(submission);
        }
        throw error;
      }
    });

  return {
    ...action,
    checked,
    recovery: recovery?.kind,
    create: (draft: Draft) => send({ id: crypto.randomUUID(), draft }, false),
    check: () => recovery !== null && action.run(() => check(recovery.submission)),
    retry: () => recovery?.kind === 'missing' && send(recovery.submission, true),
  };
}
