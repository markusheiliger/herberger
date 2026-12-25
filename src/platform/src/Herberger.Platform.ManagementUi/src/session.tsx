import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { boundedRequest } from './api/boundedRequest';
import { api, ApiError, UnconfirmedMutation } from './api/client';
import type { Me } from './api/types';

export type SessionState =
  | { kind: 'loading' }
  | { kind: 'signed-out'; confirmed?: true }
  | { kind: 'unavailable'; duringSignOut?: true }
  | (({ kind: 'no-permission'; contact: string | undefined } | { kind: 'signed-in'; me: Me }) & {
      signOutFailed?: true;
    });

interface Session {
  state: SessionState;
  refresh: () => Promise<SessionState | undefined>;
  signOut: () => Promise<void>;
  acknowledgeSignOut: () => void;
  update: (me: Me) => void;
}

const SessionContext = createContext<Session | null>(null);

async function loadSession(request: AbortController): Promise<Exclude<SessionState, { kind: 'loading' }>> {
  try {
    const { data } = await boundedRequest<Me>('/me', request);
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
  const active = useRef<AbortController | null>(null);

  const invalidate = useCallback(() => {
    active.current?.abort();
    active.current = null;
  }, []);

  const checkSession = useCallback(
    async (confirmSignOut = false) => {
      invalidate();
      const request = new AbortController();
      active.current = request;
      const loaded = await loadSession(request);
      if (active.current === request) {
        active.current = null;
        setState((current) => {
          if (!confirmSignOut && !(current.kind === 'unavailable' && current.duringSignOut)) return loaded;
          switch (loaded.kind) {
            case 'signed-out':
              return { ...loaded, confirmed: true };
            case 'unavailable':
              return { ...loaded, duringSignOut: true };
            case 'signed-in':
            case 'no-permission':
              return { ...loaded, signOutFailed: true };
          }
        });
        return loaded;
      }
    },
    [invalidate],
  );

  const refresh = useCallback(() => checkSession(), [checkSession]);

  const signOut = useCallback(async () => {
    try {
      await api('/auth/sign-out', { method: 'POST' });
    } catch (error) {
      if (error instanceof UnconfirmedMutation) {
        await checkSession(true);
        return;
      }
      throw error;
    }
    invalidate();
    setState({ kind: 'signed-out', confirmed: true });
  }, [checkSession, invalidate]);

  const acknowledgeSignOut = useCallback(() => {
    setState((current) => {
      if (current.kind === 'signed-out' && current.confirmed) return { kind: 'signed-out' };
      if (current.kind === 'signed-in' || current.kind === 'no-permission') {
        const { signOutFailed, ...session } = current;
        if (signOutFailed) return session;
      }
      return current;
    });
  }, []);
  const update = useCallback(
    (me: Me) => {
      invalidate();
      setState({ kind: 'signed-in', me });
    },
    [invalidate],
  );

  useEffect(() => {
    void refresh();
    return invalidate;
  }, [refresh, invalidate]);

  const value = useMemo(
    () => ({ state, refresh, signOut, acknowledgeSignOut, update }),
    [state, refresh, signOut, acknowledgeSignOut, update],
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
