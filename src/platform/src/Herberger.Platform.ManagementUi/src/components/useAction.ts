import { useCallback, useState } from 'react';
import { ApiError, UnconfirmedMutation } from '../api/client';
import { useNotify } from './Notices';

export interface ActionState {
  pending: boolean;
  error: ApiError | null;
  /** Runs the work; shows the pending state at once and a final notice when it ends. Returns whether it succeeded. */
  run: (work: () => Promise<string | undefined>, onUnconfirmed?: () => void) => Promise<boolean>;
}

/** One user action with pending feedback and a final success or error notice (FR-016). */
export function useAction({ inlineErrors = false } = {}): ActionState {
  const notify = useNotify();
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  const run = useCallback(
    async (work: () => Promise<string | undefined>, onUnconfirmed?: () => void) => {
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
        if (!inlineErrors || (caught instanceof UnconfirmedMutation && onUnconfirmed !== undefined)) {
          notify('error', apiError.message);
        }
        if (caught instanceof UnconfirmedMutation) onUnconfirmed?.();
        return false;
      } finally {
        setPending(false);
      }
    },
    [inlineErrors, notify],
  );

  return { pending, error, run };
}
