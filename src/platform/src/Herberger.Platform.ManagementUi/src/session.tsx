import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, ApiError } from './api/client';
import type { Me } from './api/types';

export type SessionState =
  | { kind: 'loading' }
  | { kind: 'signed-out' }
  | { kind: 'unavailable' }
  | { kind: 'no-permission'; contact: string | undefined }
  | { kind: 'signed-in'; me: Me };

interface Session {
  state: SessionState;
  refresh: () => Promise<void>;
  signOut: () => Promise<void>;
  update: (me: Me) => void;
}

const SessionContext = createContext<Session | null>(null);

async function loadSession(): Promise<SessionState> {
  try {
    const { data } = await api<Me>('/me');
    return { kind: 'signed-in', me: data };
  } catch (caught) {
    if (caught instanceof ApiError) {
      if (caught.status === 401) {
        return { kind: 'signed-out' };
      }
      if (caught.status === 403) {
        return { kind: 'no-permission', contact: caught.problem.contact };
      }
    }
    return { kind: 'unavailable' };
  }
}

/** Who is signed in: an administrator, a member without administrator access, or nobody. */
export function SessionProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<SessionState>({ kind: 'loading' });
  const version = useRef(0);

  const refresh = useCallback(async () => {
    const current = ++version.current;
    const loaded = await loadSession();
    if (current === version.current) {
      setState(loaded);
    }
  }, []);

  const signOut = useCallback(async () => {
    await api('/auth/sign-out', { method: 'POST' });
    ++version.current;
    setState({ kind: 'signed-out' });
  }, []);

  const update = useCallback((me: Me) => setState({ kind: 'signed-in', me }), []);

  useEffect(() => {
    void refresh();
    return () => {
      ++version.current;
    };
  }, [refresh]);

  const value = useMemo(() => ({ state, refresh, signOut, update }), [state, refresh, signOut, update]);
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useSession(): Session {
  const session = useContext(SessionContext);
  if (session === null) {
    throw new Error('useSession must be used inside SessionProvider.');
  }
  return session;
}
