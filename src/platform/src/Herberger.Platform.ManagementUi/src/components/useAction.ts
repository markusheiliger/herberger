import { useCallback, useState } from 'react';
import { ApiError } from '../api/client';
import { useNotify } from './Notices';

export interface ActionState {
  pending: boolean;
  error: ApiError | null;
  /** Runs the work; shows the pending state at once and a final notice when it ends. Returns whether it succeeded. */
  run: (work: () => Promise<string | undefined>, label?: string, focusSuccess?: boolean) => Promise<boolean>;
}

/** One user action with pending feedback and a final success or error notice (FR-016). */
export function useAction(): ActionState {
  const notify = useNotify();
  const [inFlight, setInFlight] = useState(0);
  const [error, setError] = useState<ApiError | null>(null);

  const run = useCallback(
    async (work: () => Promise<string | undefined>, label?: string, focusSuccess?: boolean) => {
      setInFlight((count) => count + 1);
      setError(null);
      try {
        const message = await work();
        if (message !== undefined) {
          notify('success', message, focusSuccess);
        }
        return true;
      } catch (caught) {
        const apiError =
          caught instanceof ApiError
            ? caught
            : new ApiError({
                type: 'about:blank',
                title: 'Something went wrong.',
                status: 0,
                detail: 'Something went wrong. Try again.',
              });
        setError(apiError);
        notify('error', label === undefined ? apiError.message : `${label}: ${apiError.message}`);
        return false;
      } finally {
        setInFlight((count) => count - 1);
      }
    },
    [notify],
  );

  return { pending: inFlight !== 0, error, run };
}
