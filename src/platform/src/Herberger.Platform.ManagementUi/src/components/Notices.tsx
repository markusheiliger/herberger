import { createContext, useCallback, useContext, useState, type ReactNode } from 'react';
import { useSession } from '../session';

type NoticeKind = 'success' | 'error';
type Notify = (kind: NoticeKind, message: string) => void;
type Notice = { kind: NoticeKind; message: string; scope: AbortSignal | undefined };

const NoticeContext = createContext<(notice: Notice) => void>(() => undefined);

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const { noticeScope } = useSession();
  const [notice, setNotice] = useState<Notice | null>(null);
  const visible = notice?.scope === undefined || notice.scope === noticeScope ? notice : null;
  if (visible !== notice) setNotice(null);
  const success = visible?.kind === 'success' ? visible.message : '';
  const error = visible?.kind === 'error' ? visible.message : '';

  return (
    <NoticeContext.Provider value={setNotice}>
      <div className="notices">
        <p role="status" aria-live="polite" className={success ? 'notice notice-success' : 'notice'}>
          {success}
        </p>
        <p role="alert" aria-live="assertive" className={error ? 'notice notice-error' : 'notice'}>
          {error}
        </p>
      </div>
      {children}
    </NoticeContext.Provider>
  );
}

export function useNotify(audience: 'administrator' | 'public' = 'administrator'): Notify {
  const publish = useContext(NoticeContext);
  const { noticeScope } = useSession();
  const scope = audience === 'public' ? undefined : noticeScope;
  return useCallback(
    (kind, message) => {
      if (scope === null || scope?.aborted) return;
      publish({ kind, message, scope });
    },
    [publish, scope],
  );
}
