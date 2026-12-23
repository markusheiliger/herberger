import { createContext, useCallback, useContext, useMemo, useState, type ReactNode } from 'react';

type Notify = (kind: 'success' | 'error', message: string) => void;

const NoticeContext = createContext<Notify>(() => undefined);
const MessagesContext = createContext({ success: '', error: '' });

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const [success, setSuccess] = useState('');
  const [error, setError] = useState('');

  const notify = useCallback<Notify>((kind, message) => {
    if (kind === 'success') {
      setError('');
      setSuccess(message);
    } else {
      setSuccess('');
      setError(message);
    }
  }, []);

  const value = useMemo(() => notify, [notify]);
  const messages = useMemo(() => ({ success, error }), [success, error]);

  return (
    <NoticeContext.Provider value={value}>
      <MessagesContext.Provider value={messages}>{children}</MessagesContext.Provider>
    </NoticeContext.Provider>
  );
}

export function Notices() {
  const { success, error } = useContext(MessagesContext);
  return (
    <div className="notices">
      <p role="status" aria-live="polite" className={success ? 'notice notice-success' : 'notice'}>
        {success}
      </p>
      <p role="alert" aria-live="assertive" className={error ? 'notice notice-error' : 'notice'}>
        {error}
      </p>
    </div>
  );
}

export function useNotify(): Notify {
  return useContext(NoticeContext);
}
