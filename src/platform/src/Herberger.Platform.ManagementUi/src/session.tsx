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
  noticeScope: AbortSignal | null;
  refresh: () => Promise<SessionState | undefined>;
  signOut: () => Promise<void>;
  acknowledgeSignOut: () => void;
  beginPreferenceUpdate: () => {
    isCurrent: () => boolean;
    apply: (me: Me) => boolean;
  };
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
  const [noticeScope, setNoticeScope] = useState<AbortSignal | null>(null);
  const noticeSession = useRef<{ memberId: string; scope: AbortController } | null>(null);
  const active = useRef<AbortController | null>(null);
  const revision = useRef(0);
  const signingOut = useRef(false);

  const invalidate = useCallback(() => {
    revision.current++;
    active.current?.abort();
    active.current = null;
  }, []);

  const updateNoticeSession = useCallback((memberId: string | undefined) => {
    if (noticeSession.current?.memberId === memberId) return;
    noticeSession.current?.scope.abort();
    noticeSession.current = memberId === undefined ? null : { memberId, scope: new AbortController() };
    setNoticeScope(noticeSession.current?.scope.signal ?? null);
  }, []);

  const checkSession = useCallback(
    async (confirmSignOut = false) => {
      invalidate();
      const request = new AbortController();
      active.current = request;
      const loaded = await loadSession(request);
      if (active.current === request) {
        active.current = null;
        updateNoticeSession(loaded.kind === 'signed-in' ? loaded.me.id : undefined);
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
    [invalidate, updateNoticeSession],
  );

  const refresh = useCallback(() => checkSession(), [checkSession]);

  const signOut = useCallback(async () => {
    revision.current++;
    signingOut.current = true;
    try {
      await api('/auth/sign-out', { method: 'POST' });
      invalidate();
      updateNoticeSession(undefined);
      setState({ kind: 'signed-out', confirmed: true });
    } catch (error) {
      if (error instanceof UnconfirmedMutation) {
        await checkSession(true);
        return;
      }
      throw error;
    } finally {
      signingOut.current = false;
    }
  }, [checkSession, invalidate, updateNoticeSession]);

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
  const beginPreferenceUpdate = useCallback(() => {
    const started = revision.current;
    const eligible = state.kind === 'signed-in' && active.current === null && !signingOut.current;
    const isCurrent = () => eligible && revision.current === started;
    return {
      isCurrent,
      apply(me: Me) {
        if (!isCurrent() || state.kind !== 'signed-in' || state.me.id !== me.id) return false;
        setState((current) =>
          current.kind === 'signed-in' && current.me.id === me.id
            ? { ...current, me: { ...current.me, notificationEmailsEnabled: me.notificationEmailsEnabled } }
            : current,
        );
        return true;
      },
    };
  }, [state]);

  useEffect(() => {
    void refresh();
    return invalidate;
  }, [refresh, invalidate]);

  const value = useMemo(
    () => ({ state, noticeScope, refresh, signOut, acknowledgeSignOut, beginPreferenceUpdate }),
    [state, noticeScope, refresh, signOut, acknowledgeSignOut, beginPreferenceUpdate],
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
