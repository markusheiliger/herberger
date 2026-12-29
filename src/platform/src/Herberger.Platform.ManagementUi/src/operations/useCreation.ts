import { useState } from 'react';
import { api, ApiError } from '../api/client';
import { useAction } from '../components/useAction';
import { isAmbiguous } from './reconcileMutation';

type Attempt<T> = { creationId: string; values: T };
type Unconfirmed<T> = { attempt: Attempt<T>; missing: boolean };

export function useCreation<T, TRecord>(
  createPath: string,
  recordPath: (id: string) => string,
  onCreated: (record: TRecord) => string,
  describe: (values: T) => string,
  idField: 'creationId' | 'registrationId' = 'creationId',
) {
  const action = useAction();
  const [unconfirmed, setUnconfirmed] = useState<Unconfirmed<T> | null>(null);
  const [submittedValues, setSubmittedValues] = useState<T | null>(null);

  const check = async (attempt: Attempt<T>) => {
    let data: TRecord;
    try {
      ({ data } = await api<TRecord>(recordPath(attempt.creationId), { signal: AbortSignal.timeout(5000) }));
    } catch (error) {
      const missing = error instanceof ApiError && error.status === 404;
      setUnconfirmed({ attempt, missing });
      throw new ApiError({
        type: 'about:blank',
        title: 'Creation not confirmed',
        status: missing ? 404 : 0,
        detail: missing
          ? 'No record was found for this submission. Check again or explicitly retry the original values.'
          : 'The record could not be checked. Check again before retrying.',
      });
    }
    setUnconfirmed(null);
    return onCreated(data);
  };

  const submit = (attempt: Attempt<T>, retry: boolean) =>
    action.run(
      async () => {
        setSubmittedValues(attempt.values);
        let data: TRecord;
        try {
          ({ data } = await api<TRecord>(createPath, {
            method: 'POST',
            body: { ...attempt.values, [idField]: attempt.creationId },
          }));
        } catch (error) {
          if (isAmbiguous(error) || (retry && error instanceof ApiError && error.status === 409)) {
            return await check(attempt);
          }
          throw error;
        }
        setUnconfirmed(null);
        return onCreated(data);
      },
      describe(attempt.values),
      retry,
    );

  return {
    ...action,
    submittedValues,
    unconfirmed: unconfirmed !== null,
    canRetry: unconfirmed?.missing === true,
    create: (values: T) => submit({ creationId: crypto.randomUUID(), values }, false),
    checkAgain: () =>
      unconfirmed === null
        ? Promise.resolve(false)
        : action.run(() => check(unconfirmed.attempt), describe(unconfirmed.attempt.values), true),
    retryOriginal: () => (unconfirmed?.missing === true ? submit(unconfirmed.attempt, true) : Promise.resolve(false)),
  };
}
