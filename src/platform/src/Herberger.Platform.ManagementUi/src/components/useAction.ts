import { useCallback, useState } from 'react';
import { ApiError } from '../api/client';
import { useNotify } from './Notices';

export interface ActionState {
  pending: boolean;
  error: ApiError | null;
  clearError: () => void;
  /** Runs the work; shows the pending state at once and a final notice when it ends. Returns whether it succeeded. */
  run: (work: () => Promise<string | undefined>) => Promise<boolean>;
}

/** One user action with pending feedback and a final success or error notice (FR-016). */
export function useAction({ notifyError = true } = {}): ActionState {
  const notify = useNotify();
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  const run = useCallback(
    async (work: () => Promise<string | undefined>) => {
      setPending(true);
      setError(null);
      try {
        const message = await work();
        if (message !== undefined) {
          notify('success', message);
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
        if (notifyError) {
          notify('error', apiError.message);
        }
        return false;
      } finally {
        setPending(false);
      }
    },
    [notify, notifyError],
  );

  return { pending, error, run, clearError: () => setError(null) };
}
