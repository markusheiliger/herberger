import {
  createContext,
  Fragment,
  useCallback,
  useContext,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type ReactNode,
} from 'react';
import { createPortal } from 'react-dom';
import { useSession } from '../session';

type NoticeKind = 'success' | 'error';
type DismissNotice = () => void;
type Notify = (kind: NoticeKind, message: string) => DismissNotice | undefined;
type Notice = { kind: NoticeKind; message: string; scope: AbortSignal | undefined; pageOnly: boolean };
type PublishedNotice = Notice & { id: number };
type ModalTargets = { updates: HTMLElement; errors: HTMLElement };

const NoticeContext = createContext<(notice: Notice | null) => DismissNotice | undefined>(() => undefined);
const ModalContext = createContext<{
  target: ModalTargets | undefined;
  register: (target: ModalTargets) => () => void;
} | null>(null);
export const FeedbackSurface = createContext<HTMLElement | null>(null);

export function useRegisterModalFeedback() {
  return useContext(ModalContext)?.register;
}

/** Mirror feedback without moving its page DOM or placing actions from the page in the dialog. */
export function ModalFeedback({ children }: { children: ReactNode }) {
  const target = useContext(ModalContext)?.target?.updates;
  const surface = useContext(FeedbackSurface);
  return target === undefined || target === surface ? null : createPortal(children, target);
}

/** Present a new actionable error only in the dialog that was active when it arrived. */
export function ModalErrorFeedback({ occurrence, children }: { occurrence: object; children: ReactNode }) {
  const target = useContext(ModalContext)?.target;
  const surface = useContext(FeedbackSurface);
  const [delivery, setDelivery] = useState({ occurrence, target });
  if (delivery.occurrence !== occurrence) {
    setDelivery({ occurrence, target });
  } else if (delivery.target !== undefined && delivery.target !== target) {
    setDelivery({ occurrence, target: undefined });
  }
  return target === undefined || target !== delivery.target || target.updates === surface
    ? null
    : createPortal(children, target.errors);
}

/**
 * The final-state notices of every action (docs/ux-conventions.md § Feedback). Both live regions are always in
 * the page, so assistive technology announces changes: successes politely, errors assertively.
 */
export function NoticeProvider({ children }: { children: ReactNode }) {
  const { noticeScope } = useSession();
  const [dialogs, setDialogs] = useState<ModalTargets[]>([]);
  const register = useCallback((target: ModalTargets) => {
    setDialogs((current) => [...current, target]);
    return () => setDialogs((current) => current.filter((dialog) => dialog !== target));
  }, []);
  const target = dialogs.at(-1);
  const modal = useMemo(() => ({ target, register }), [target, register]);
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
    if (notice !== null) {
      return () => setNotices((current) => current.filter(({ id }) => id !== notice.id));
    }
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
      <ModalContext.Provider value={modal}>
        <div className="notices">
          <NoticeRegion kind="success" notices={successes} />
          <NoticeRegion kind="error" notices={errors} />
        </div>
        <ModalFeedback>
          <ModalNotices notices={visible} />
        </ModalFeedback>
        {children}
      </ModalContext.Provider>
    </NoticeContext.Provider>
  );
}

function ModalNotices({ notices }: { notices: PublishedNotice[] }) {
  // Notices already present when the dialog opened are not new updates.
  const [previous] = useState(() => new Set(notices.map(({ id }) => id)));
  const updates = notices.filter(({ id, pageOnly }) => !pageOnly && !previous.has(id));
  return (
    <div className="notices">
      <NoticeRegion kind="success" notices={updates.filter(({ kind }) => kind === 'success')} mirrored />
      <NoticeRegion kind="error" notices={updates.filter(({ kind }) => kind === 'error')} mirrored />
    </div>
  );
}

interface FeedbackResult {
  key: string;
  message: string;
  occurrence?: object;
}

export function FeedbackRegion({
  error,
  children,
  results = [],
  showRetained = false,
}: {
  error?: boolean;
  children?: ReactNode;
  results?: FeedbackResult[];
  showRetained?: boolean;
}) {
  // The portal mounts afresh for each dialog. Ignore its opening snapshot until each result changes or clears.
  const [prior, setPrior] = useState(() => new Map(results.map((item) => [item.key, item.occurrence ?? item.message])));
  const retained = new Map<string, object | string>();
  for (const { key, message, occurrence } of results) {
    const value = occurrence ?? message;
    if (prior.get(key) === value) retained.set(key, value);
  }
  if (retained.size !== prior.size) setPrior(retained);

  return (
    <>
      <div className="modal-feedback-update" aria-live={error ? 'assertive' : 'polite'} aria-relevant="additions text">
        {children}
        {results.map(({ key, message }) => (retained.has(key) ? null : <p key={key}>{message}</p>))}
      </div>
      {showRetained && retained.size > 0 && (
        <div className={error ? 'modal-feedback-error' : undefined}>
          {results.map(({ key, message }) => (retained.has(key) ? <p key={key}>{message}</p> : null))}
        </div>
      )}
    </>
  );
}

function NoticeRegion({
  kind,
  notices,
  mirrored = false,
}: {
  kind: NoticeKind;
  notices: PublishedNotice[];
  mirrored?: boolean;
}) {
  const success = kind === 'success';
  // A mirror announces updates without adding competing roles to the dialog's own feedback.
  const role = mirrored ? undefined : success ? 'status' : 'alert';
  return (
    <p
      role={role}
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

export function useNoticeActions(audience: NoticeAudience = 'administrator', pageOnly = false) {
  const publish = useContext(NoticeContext);
  const { noticeScope } = useSession();
  const scope = audience === 'public' ? undefined : noticeScope;
  const notify = useCallback<Notify>(
    (kind, message) => {
      if (scope === null || scope?.aborted) return;
      return publish({ kind, message, scope, pageOnly });
    },
    [publish, scope, pageOnly],
  );
  const begin = useCallback(() => {
    if (scope === null || scope?.aborted) return;
    publish(null);
  }, [publish, scope]);
  return { notify, begin };
}

export function useNotify(audience?: NoticeAudience, placement?: 'page'): Notify {
  return useNoticeActions(audience, placement === 'page').notify;
}
