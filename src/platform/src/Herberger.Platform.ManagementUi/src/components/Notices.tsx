import {
  createContext,
  Fragment,
  useCallback,
  useContext,
  useLayoutEffect,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { useSession } from '../session';

type NoticeKind = 'success' | 'error';
type Notify = (kind: NoticeKind, message: string) => void;
type Notice = { kind: NoticeKind; message: string; scope: AbortSignal | undefined };
type PublishedNotice = Notice & { id: number };

const NoticeContext = createContext<(notice: Notice | null) => void>(() => undefined);

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const { noticeScope } = useSession();
  const [notices, setNotices] = useState<PublishedNotice[]>([]);
  const nextId = useRef(0);
  const presented = useRef(0);
  const publish = useCallback((message: Notice | null) => {
    // Retire only results already committed to the live regions, not updates queued in this render batch.
    const cutoff = presented.current;
    const notice = message === null ? null : { ...message, id: ++nextId.current };
    setNotices((current) => {
      const unpresented = current.filter(({ id }) => id > cutoff);
      return notice === null ? unpresented : [...unpresented, notice];
    });
  }, []);
  const visible = notices.filter(({ scope }) => scope === undefined || scope === noticeScope);
  if (visible.length !== notices.length) setNotices(visible);
  useLayoutEffect(() => {
    const last = visible.at(-1);
    if (last !== undefined) presented.current = last.id;
  }, [visible]);
  const successes = visible.filter(({ kind }) => kind === 'success');
  const errors = visible.filter(({ kind }) => kind === 'error');

  return (
    <NoticeContext.Provider value={publish}>
      <div className="notices">
        <NoticeRegion kind="success" notices={successes} />
        <NoticeRegion kind="error" notices={errors} />
      </div>
      {children}
    </NoticeContext.Provider>
  );
}

function NoticeRegion({ kind, notices }: { kind: NoticeKind; notices: PublishedNotice[] }) {
  const success = kind === 'success';
  return (
    <p
      role={success ? 'status' : 'alert'}
      aria-live={success ? 'polite' : 'assertive'}
      className={notices.length ? `notice notice-${kind}` : 'notice'}
    >
      {notices.map(({ id, message }, index) => (
        <Fragment key={id}>
          {index > 0 && <br />}
          <span>{message}</span>
        </Fragment>
      ))}
    </p>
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
  const begin = useCallback(() => {
    if (scope === null || scope?.aborted) return;
    publish(null);
  }, [publish, scope]);
  return { notify, begin };
}

export function useNotify(audience?: NoticeAudience): Notify {
  return useNoticeActions(audience).notify;
}
