import { useCallback, useState } from 'react';
import { ApiError } from '../api/client';
import { useNoticeActions } from './Notices';

export interface ActionState {
  pending: boolean;
  error: ApiError | null;
  /** Runs the work; shows the pending state at once and a final notice when it ends. Returns whether it succeeded. */
  run: (work: () => Promise<string | undefined>) => Promise<boolean>;
}

/** One user action with pending feedback and a final success or error notice (FR-016). */
export function useAction({
  inlineErrors = false,
  audience,
  isDenied,
  validationFields,
}: {
  inlineErrors?: boolean | ((error: ApiError) => boolean);
  audience?: Parameters<typeof useNoticeActions>[0];
  isDenied?: (() => boolean) | undefined;
  validationFields?: readonly string[] | undefined;
} = {}): ActionState {
  const { notify, begin } = useNoticeActions(audience);
  const [pending, setPending] = useState(false);
  const [error, setError] = useState<ApiError | null>(null);

  const run = useCallback(
    async (work: () => Promise<string | undefined>) => {
      begin();
      setPending(true);
      setError(null);
      try {
        const message = await work();
        if (message !== undefined && !isDenied?.()) {
          notify('success', message);
        }
        return true;
      } catch (caught) {
        if (isDenied?.()) return false;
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
        if (!(typeof inlineErrors === 'function' ? inlineErrors(apiError) : inlineErrors)) {
          notify('error', validationFields === undefined ? apiError.message : apiError.formMessage(validationFields));
        }
        return false;
      } finally {
        setPending(false);
      }
    },
    [begin, inlineErrors, isDenied, notify, validationFields],
  );

  return { pending, error, run };
}
