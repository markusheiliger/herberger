import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { api, ApiError } from './api/client';
import type { Me } from './api/types';

export type SessionState =
  | { kind: 'loading' }
  | { kind: 'unavailable'; error: string }
  | { kind: 'signed-out' }
  | { kind: 'no-permission'; contact: string | undefined }
  | { kind: 'signed-in'; me: Me };

interface Session {
  state: SessionState;
  refresh: () => Promise<void>;
  signOut: () => Promise<void>;
  signingOut: boolean;
  signOutError: string | null;
  update: (me: Me) => void;
}

const SessionContext = createContext<Session | null>(null);

async function loadSession(): Promise<SessionState> {
  try {
    const { data } = await api<Me>('/me');
    return { kind: 'signed-in', me: data };
  } catch (caught) {
    if (caught instanceof ApiError && caught.status === 403) {
      return { kind: 'no-permission', contact: caught.problem.contact };
    }
    if (caught instanceof ApiError && caught.status === 401) {
      return { kind: 'signed-out' };
    }
    return { kind: 'unavailable', error: 'Your session could not be checked. Try again.' };
  }
}

/** Who is signed in: an administrator, a member without administrator access, or nobody. */
export function SessionProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<SessionState>({ kind: 'loading' });
  const [signingOut, setSigningOut] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);

  const refresh = useCallback(async () => {
    setState({ kind: 'loading' });
    setState(await loadSession());
  }, []);

  const signOut = useCallback(async () => {
    setSigningOut(true);
    setSignOutError(null);
    try {
      await api('/auth/sign-out', { method: 'POST' });
      setState({ kind: 'signed-out' });
    } catch (error) {
      setSignOutError(error instanceof ApiError ? error.message : 'Sign-out could not be confirmed. Try again.');
    } finally {
      setSigningOut(false);
    }
  }, []);

  const update = useCallback((me: Me) => setState({ kind: 'signed-in', me }), []);

  useEffect(() => {
    let cancelled = false;
    void loadSession().then((loaded) => {
      if (!cancelled) {
        setState(loaded);
      }
    });
    return () => {
      cancelled = true;
    };
  }, []);

  const value = useMemo(
    () => ({ state, refresh, signOut, signingOut, signOutError, update }),
    [state, refresh, signOut, signingOut, signOutError, update],
  );
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession(): Session {
  const session = useContext(SessionContext);
  if (session === null) {
    throw new Error('useSession must be used inside SessionProvider.');
  }
  return session;
}
