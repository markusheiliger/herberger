import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { api, ApiError } from './api/client';
import type { Me } from './api/types';
import { isAmbiguous } from './operations/reconcileMutation';

export type SessionState =
  | { kind: 'loading' }
  | { kind: 'error'; message: string }
  | { kind: 'signed-out'; explicit?: true }
  | { kind: 'no-permission'; contact: string | undefined }
  | { kind: 'signed-in'; me: Me };

interface Session {
  state: SessionState;
  refresh: () => Promise<SessionState>;
  signOut: () => Promise<void>;
  update: (me: Me) => void;
}

const SessionContext = createContext<Session | null>(null);

async function loadSession(signal?: AbortSignal): Promise<SessionState> {
  try {
    const { data } = await api<Me>('/me', signal === undefined ? {} : { signal });
    return { kind: 'signed-in', me: data };
  } catch (caught) {
    if (caught instanceof ApiError) {
      if (caught.status === 403) {
        return { kind: 'no-permission', contact: caught.problem.contact };
      }
      if (caught.status === 401) {
        return { kind: 'signed-out' };
      }
    }
    return { kind: 'error', message: 'Your session could not be checked. Try again.' };
  }
}

/** Who is signed in: an administrator, a member without administrator access, or nobody. */
export function SessionProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<SessionState>({ kind: 'loading' });
  const revision = useRef(0);

  const invalidateReads = useCallback(() => {
    revision.current++;
  }, []);

  const read = useCallback(async () => {
    const requested = ++revision.current;
    const next = await loadSession(AbortSignal.timeout(5000));
    if (revision.current === requested) {
      setState(next);
    }
    return next;
  }, []);

  const refresh = useCallback(() => {
    setState({ kind: 'loading' });
    return read();
  }, [read]);

  const signOut = useCallback(async () => {
    try {
      await api('/auth/sign-out', { method: 'POST' });
    } catch (error) {
      if (!isAmbiguous(error)) {
        throw error;
      }
      const current = await loadSession(AbortSignal.timeout(5000));
      if (current.kind !== 'signed-out') {
        throw new ApiError({
          type: 'about:blank',
          status: 0,
          title: 'Sign-out could not be confirmed.',
          detail:
            current.kind === 'error'
              ? 'Sign-out could not be confirmed because the session could not be checked. Reload to check your session.'
              : 'Your session is still signed in. Sign out again to end it.',
        });
      }
    }
    invalidateReads();
    setState({ kind: 'signed-out', explicit: true });
  }, [invalidateReads]);

  const update = useCallback(
    (me: Me) => {
      invalidateReads();
      setState({ kind: 'signed-in', me });
    },
    [invalidateReads],
  );

  useEffect(() => {
    void read();
    return invalidateReads;
  }, [invalidateReads, read]);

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
