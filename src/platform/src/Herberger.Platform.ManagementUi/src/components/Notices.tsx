import { createContext, useCallback, useContext, useLayoutEffect, useRef, useState, type ReactNode } from 'react';

type Notice = { kind: 'success' | 'error'; message: string; focusFrom?: HTMLElement };
type Notify = (kind: Notice['kind'], message: string, focusFrom?: HTMLElement) => void;

const NoticeContext = createContext<Notify>(() => undefined);

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const [notice, setNotice] = useState<Notice | null>(null);
  const result = useRef<HTMLParagraphElement>(null);

  const notify = useCallback<Notify>((kind, message, focusFrom) => {
    setNotice(focusFrom && focusFrom === document.activeElement ? { kind, message, focusFrom } : { kind, message });
  }, []);

  useLayoutEffect(() => {
    if (notice?.focusFrom && !notice.focusFrom.isConnected && document.activeElement === document.body) {
      result.current?.focus();
    }
  }, [notice]);

  const success = notice?.kind === 'success' ? notice.message : '';
  const error = notice?.kind === 'error' ? notice.message : '';

  return (
    <NoticeContext.Provider value={notify}>
      <div className="notices">
        <p
          role="status"
          aria-live="polite"
          ref={result}
          tabIndex={-1}
          className={success ? 'notice notice-success' : 'notice'}
        >
          {success}
        </p>
        <ErrorNotice message={error} />
      </div>
      {children}
    </NoticeContext.Provider>
  );
}

export function ErrorNotice({ message, id }: { message: string; id?: string }) {
  return (
    <p id={id} role="alert" aria-live="assertive" className={message ? 'notice notice-error' : 'notice'}>
      {message}
    </p>
  );
}

export function useNotify(): Notify {
  return useContext(NoticeContext);
}
