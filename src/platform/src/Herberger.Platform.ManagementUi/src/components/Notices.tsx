import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react';
import { useSession } from '../session';

type NoticeKind = 'success' | 'error';
type Notify = (kind: NoticeKind, message: string) => void;
type Notice = { kind: NoticeKind; message: string; scope: AbortSignal | undefined };

const NoticeContext = createContext<(notice: Notice | null) => void>(() => undefined);

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const { noticeScope } = useSession();
  const [notice, setNotice] = useState<(Notice & { id: number }) | null>(null);
  const nextId = useRef(0);
  const publish = useCallback((message: Notice | null) => {
    setNotice(message === null ? null : { ...message, id: ++nextId.current });
  }, []);
  const visible = notice?.scope === undefined || notice.scope === noticeScope ? notice : null;
  if (visible !== notice) setNotice(null);
  const success = visible?.kind === 'success' ? visible : null;
  const error = visible?.kind === 'error' ? visible : null;

  return (
    <NoticeContext.Provider value={publish}>
      <div className="notices">
        <p role="status" aria-live="polite" className={success ? 'notice notice-success' : 'notice'}>
          {success && <span key={success.id}>{success.message}</span>}
        </p>
        <p role="alert" aria-live="assertive" className={error ? 'notice notice-error' : 'notice'}>
          {error && <span key={error.id}>{error.message}</span>}
        </p>
      </div>
      {children}
    </NoticeContext.Provider>
  );
}

type NoticeAudience = 'administrator' | 'public';

export function useNoticeActions(audience: NoticeAudience = 'administrator') {
  const publish = useContext(NoticeContext);
  const { noticeScope } = useSession();
  const scope = audience === 'public' ? undefined : noticeScope;
  const notify = useCallback<Notify>(
    (kind, message) => {
      if (scope === null || scope?.aborted) return;
      publish({ kind, message, scope });
    },
    [publish, scope],
  );
  const clear = useCallback(() => {
    if (scope === null || scope?.aborted) return;
    publish(null);
  }, [publish, scope]);
  return { notify, clear };
}

export function useNotify(audience?: NoticeAudience): Notify {
  return useNoticeActions(audience).notify;
}
