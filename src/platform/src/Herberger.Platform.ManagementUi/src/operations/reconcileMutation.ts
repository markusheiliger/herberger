import { api, ApiError } from '../api/client';

export function isAmbiguous(error: unknown): boolean {
  return error instanceof ApiError && (error.status === 0 || error.status >= 500);
}

/** Check the submitted target, never replay the write. A missing record and a failed read mean different things. */
export async function reconcileMutation<T>(
  write: () => Promise<T>,
  recordPath: string,
  confirms: (record: T) => boolean = () => true,
): Promise<T> {
  try {
    return await write();
  } catch (error) {
    if (!isAmbiguous(error)) {
      throw error;
    }
  }

  const record = await readMutationRecord<T>(recordPath);
  if (!confirms(record)) {
    throw unconfirmed(
      'The current record does not show this change. Review it before deciding whether to try again.',
      409,
    );
  }
  return record;
}

export async function readMutationRecord<T>(recordPath: string): Promise<T> {
  try {
    return (await api<T>(recordPath, { signal: AbortSignal.timeout(5000) })).data;
  } catch (error) {
    if (error instanceof ApiError && error.status === 404) {
      throw unconfirmed(
        'No matching record was found. Reload the current record before deciding whether to try again.',
        404,
      );
    }
    throw unconfirmed('The record could not be checked. Check the current record before attempting this change again.');
  }
}

// Invitation and recovery links must not expose a record or reveal whether an account exists.
export async function submitPrivateAccountAction(write: () => Promise<unknown>, guidance: string): Promise<void> {
  try {
    await write();
  } catch (error) {
    if (!isAmbiguous(error)) {
      throw error;
    }
    throw unconfirmed(guidance);
  }
}

function unconfirmed(detail: string, status = 0) {
  return new ApiError({
    type: 'about:blank',
    title: 'The change could not be confirmed.',
    status,
    detail: `The change could not be confirmed. ${detail}`,
  });
}
