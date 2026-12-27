import { useCallback, useLayoutEffect, useRef, useState } from 'react';
import { ApiError } from '../api/client';
import { useNoticeActions } from './Notices';

type FieldValues = Readonly<Record<string, unknown>>;
// A recovery retry can send the original draft even if the form now displays different values.
type Submission = { submitted: FieldValues; current?: FieldValues };
const staleRejection = 'The earlier submission was rejected. Review and submit the current draft.';

export interface ActionState {
  pending: boolean;
  error: ApiError | null;
  requestError: string | null;
  fieldErrors: ReadonlyMap<string, string>;
  editField: (field: string, value: unknown) => void;
  /** Runs the work; shows the pending state at once and a final notice when it ends. Returns whether it succeeded. */
  run: (work: () => Promise<string | undefined>, fields?: Submission) => Promise<boolean>;
}

function corrections(error: ApiError, fields: FieldValues, conflictField: string | undefined) {
  const result = new Map<string, string>();
  if (error.status !== 400 && error.status !== 409) return result;
  for (const field of Object.keys(fields)) {
    const message = error.fieldError(field);
    if (message !== undefined) result.set(field, message);
  }
  if (result.size === 0 && error.status === 409 && conflictField !== undefined) {
    result.set(conflictField, error.message);
  }
  return result;
}

/** One user action with pending feedback and a final success or error notice (FR-016). */
export function useAction({
  inlineErrors = false,
  audience,
  isDenied,
  conflictField,
}: {
  inlineErrors?: boolean | ((error: ApiError) => boolean);
  audience?: Parameters<typeof useNoticeActions>[0];
  isDenied?: (() => boolean) | undefined;
  conflictField?: string | undefined;
} = {}): ActionState {
  const { notify, begin } = useNoticeActions(audience);
  const [pending, setPending] = useState(false);
  const [failure, setFailure] = useState<{ error: ApiError; requestError: string | null } | null>(null);
  const [fieldErrors, setFieldErrors] = useState<ReadonlyMap<string, string>>(new Map());
  const activeFields = useRef<Map<string, unknown> | null>(null);
  const fieldNotices = useRef(new Map<string, { fields: Set<string>; dismiss: () => void }>());

  const clearFieldNotices = useCallback(() => {
    for (const { dismiss } of fieldNotices.current.values()) dismiss();
    fieldNotices.current.clear();
  }, []);

  useLayoutEffect(
    () => () => {
      activeFields.current = null;
      clearFieldNotices();
    },
    [clearFieldNotices],
  );

  const editField = (field: string, value: unknown) => {
    activeFields.current?.set(field, value);
    for (const [message, notice] of fieldNotices.current) {
      if (notice.fields.delete(field) && notice.fields.size === 0) {
        notice.dismiss();
        fieldNotices.current.delete(message);
      }
    }
    setFieldErrors((current) => {
      if (!current.has(field)) return current;
      const next = new Map(current);
      next.delete(field);
      return next;
    });
  };

  const run = useCallback(
    async (work: () => Promise<string | undefined>, fields?: Submission) => {
      const live = fields === undefined ? null : new Map(Object.entries(fields.current ?? fields.submitted));
      activeFields.current = live;
      clearFieldNotices();
      begin();
      setPending(true);
      setFailure(null);
      setFieldErrors(new Map());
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
        const inline = typeof inlineErrors === 'function' ? inlineErrors(apiError) : inlineErrors;
        const rejected =
          fields === undefined ? new Map<string, string>() : corrections(apiError, fields.submitted, conflictField);
        let requestError = rejected.size === 0 ? apiError.message : null;
        if (rejected.size > 0 && fields !== undefined && live !== null && activeFields.current === live) {
          const applicable = new Map<string, string>();
          for (const [field, message] of rejected) {
            if (!Object.is(live.get(field), fields.submitted[field])) continue;
            applicable.set(field, message);
            if (inline) continue;
            const existing = fieldNotices.current.get(message);
            if (existing !== undefined) {
              existing.fields.add(field);
            } else {
              const dismiss = notify('error', message);
              if (dismiss !== undefined) fieldNotices.current.set(message, { fields: new Set([field]), dismiss });
            }
          }
          setFieldErrors(applicable);
          if (applicable.size === 0) requestError = staleRejection;
        }
        setFailure({ error: apiError, requestError });
        if (requestError !== null && !inline) notify('error', requestError);
        return false;
      } finally {
        if (activeFields.current === live) activeFields.current = null;
        setPending(false);
      }
    },
    [begin, clearFieldNotices, conflictField, inlineErrors, isDenied, notify],
  );

  return {
    pending,
    error: failure?.error ?? null,
    requestError: failure?.requestError ?? null,
    fieldErrors,
    editField,
    run,
  };
}
