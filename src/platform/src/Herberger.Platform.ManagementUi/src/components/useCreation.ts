import { useState } from 'react';
import { api, pagePath, UnconfirmedMutation, type Page } from '../api/client';
import { withRequestDeadline } from '../api/requestDeadline';
import { useAction } from './useAction';

export function useCreation<TDraft extends object, TRecord extends { id: string }>(
  createPath: string,
  listPath: string,
  onCreated: (record: TRecord, draft: TDraft) => string,
) {
  const action = useAction();
  const [unconfirmed, setUnconfirmed] = useState<{ id: string; draft: TDraft } | null>(null);

  const check = async ({ id, draft }: NonNullable<typeof unconfirmed>) => {
    const record = await withRequestDeadline(
      async (signal) => {
        let cursor: string | null = null;
        do {
          signal.throwIfAborted();
          const { data }: { data: Page<TRecord> } = await api<Page<TRecord>>(pagePath(listPath, cursor), { signal });
          const match = data.items.find((item) => item.id === id);
          if (match !== undefined) return match;
          cursor = data.nextCursor;
        } while (cursor !== null);
      },
      new AbortController(),
      new Error('Checking the submission timed out.'),
    ).catch(() => {
      throw new UnconfirmedMutation('The check is unavailable. Check your connection and try checking again.');
    });
    if (record === undefined) {
      throw new UnconfirmedMutation('The submission was not found yet. Check again before sending another.');
    }
    setUnconfirmed(null);
    return onCreated(record, draft);
  };

  return {
    ...action,
    unconfirmed: unconfirmed !== null,
    submit: (draft: TDraft) => {
      if (action.pending || unconfirmed !== null) return;
      void action.run(async () => {
        const submission = { id: crypto.randomUUID(), draft };
        let record: TRecord;
        try {
          ({ data: record } = await api<TRecord>(createPath, {
            method: 'POST',
            body: { ...draft, creationId: submission.id },
          }));
        } catch (error) {
          if (!(error instanceof UnconfirmedMutation)) throw error;
          setUnconfirmed(submission);
          return check(submission);
        }
        return onCreated(record, draft);
      });
    },
    retry: () => {
      if (!action.pending && unconfirmed !== null) void action.run(() => check(unconfirmed));
    },
  };
}
