import { createContext, useCallback, useContext, useRef, useState, type ReactNode } from 'react';
import { useSession } from '../session';

type Kind = 'success' | 'error';
type Notify = (kind: Kind, message: string, focus?: boolean) => void;
type Notice = { id: number; kind: Kind; message: string; focus: boolean };

const NoticeContext = createContext<Notify>(() => undefined);

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const { state } = useSession();
  const owner = state.kind === 'signed-in' ? state.me.id : null;
  const [history, setHistory] = useState<{ owner: string | null; notices: Notice[] }>({ owner, notices: [] });
  if (history.owner !== owner) {
    setHistory({ owner, notices: [] });
  }
  const { notices } = history;
  const nextId = useRef(0);

  const notify = useCallback<Notify>(
    (kind, message, focus = false) => {
      const notice = { id: nextId.current++, kind, message, focus };
      setHistory((current) => (current.owner === owner ? { owner, notices: [...current.notices, notice] } : current));
    },
    [owner],
  );

  return (
    <NoticeContext.Provider value={notify}>
      <div className="notices">
        <NoticeRegion kind="success" notices={notices} />
        <NoticeRegion kind="error" notices={notices} />
        {notices.length > 0 && (
          <button
            type="button"
            onClick={() => {
              setHistory({ owner, notices: [] });
              document.querySelector<HTMLElement>('main h1')?.focus();
            }}
          >
            Clear notices
          </button>
        )}
      </div>
      {children}
    </NoticeContext.Provider>
  );
}

function NoticeRegion({ kind, notices }: { kind: Kind; notices: Notice[] }) {
  return (
    <div
      role={kind === 'success' ? 'status' : 'alert'}
      aria-live={kind === 'success' ? 'polite' : 'assertive'}
      aria-atomic="false"
    >
      {notices
        .filter((notice) => notice.kind === kind)
        .map((notice) => (
          <NoticeMessage key={notice.id} notice={notice} />
        ))}
    </div>
  );
}

function NoticeMessage({ notice }: { notice: Notice }) {
  const focus = useCallback(
    (element: HTMLParagraphElement | null) => {
      if (element !== null && notice.focus) {
        requestAnimationFrame(() => element.focus());
      }
    },
    [notice.focus],
  );
  return (
    <p ref={focus} tabIndex={-1} className={`notice notice-${notice.kind}`}>
      {notice.message}
    </p>
  );
}

export function useNotify(): Notify {
  return useContext(NoticeContext);
}
