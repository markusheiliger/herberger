import { useEffect, useEffectEvent, useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { api, ApiError, apiText, isUnconfirmed, pagePath } from '../api/client';
import type { AttemptHistory, ManagerAttempt, StaffManager, StaffManagerRegistered } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { ErrorNotice } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { attemptResultLabel, formatDateTime, jobKindLabel, managerStatusLabel } from '../format';

/**
 * Staff Manager registrations (FR-010): register a trusted contributor's Manager, show its secret once, see the
 * jobs it claimed, and revoke it.
 */
export function StaffManagers() {
  const list = usePagedList<StaffManager>('/staff-managers');
  const [secret, setSecret] = useState<StaffManagerRegistered | null>(null);
  const [revoking, setRevoking] = useState<StaffManager | null>(null);
  const [inspecting, setInspecting] = useState<StaffManager | null>(null);
  const revoke = useAction();

  const confirmRevoke = async () => {
    const manager = revoking;
    if (manager === null) {
      return;
    }
    const ok = await revoke.run(async () => {
      const { data } = await api<StaffManager>(`/staff-managers/${manager.id}/revoke`, { method: 'POST' });
      list.replace(data, (m) => m.id);
      return `${manager.displayName} is revoked. Its secret no longer works. Check settlement to follow its running jobs.`;
    });
    setRevoking(null);
    if (!ok) {
      list.reload();
    }
  };

  return (
    <>
      <PageTitle title="Staff Managers" />
      <p>
        Staff Managers are computers of trusted contributors that run processing jobs for the club. They see only the
        jobs they claim, never members, teams or other club data.
      </p>
      <RegisterForm
        onRegistered={(registered) => {
          const { secret: registrationSecret, ...manager } = registered;
          list.prepend({ ...manager, revokedAt: null, lastSeenAt: null, settlementStatus: null });
          setSecret({ ...manager, secret: registrationSecret });
        }}
        onRecovered={list.prepend}
      />
      <h2>All registrations</h2>
      <DataTable
        caption="Staff Manager registrations"
        list={list}
        rowKey={(m) => m.id}
        empty="No Staff Manager is registered yet. Register one with the form above."
        columns={[
          { header: 'Name', cell: (m) => m.displayName },
          { header: 'Contact email', cell: (m) => m.contactEmail },
          { header: 'Status', cell: (m) => managerStatusLabel(m.status) },
          {
            header: 'Revocation settlement',
            cell: (m) =>
              m.status === 'revoked' ? (
                <Settlement manager={m} onUpdate={(updated) => list.replace(updated, (row) => row.id)} />
              ) : (
                '—'
              ),
          },
          { header: 'Last seen', cell: (m) => (m.lastSeenAt ? formatDateTime(m.lastSeenAt) : 'Not yet') },
          { header: 'Registered', cell: (m) => formatDateTime(m.registeredAt) },
          {
            header: 'Actions',
            cell: (m) => (
              <div className="row-actions">
                <button type="button" aria-label={`Show jobs of ${m.displayName}`} onClick={() => setInspecting(m)}>
                  Show jobs
                </button>
                {m.status === 'active' ? (
                  <button
                    type="button"
                    className="danger"
                    aria-label={`Revoke ${m.displayName}`}
                    onClick={() => setRevoking(m)}
                  >
                    Revoke
                  </button>
                ) : null}
              </div>
            ),
          },
        ]}
      />
      {secret === null ? null : <SecretDialog registered={secret} onClose={() => setSecret(null)} />}
      {inspecting === null ? null : <AttemptsDialog manager={inspecting} onClose={() => setInspecting(null)} />}
      <ConfirmDialog
        open={revoking !== null}
        title="Revoke Staff Manager"
        message={`Revoke ${revoking?.displayName ?? ''}? Its secret stops working at once and an email is queued for ${revoking?.contactEmail ?? ''}. The Platform settles running jobs in the background. This can't be undone; register it again to continue.`}
        confirmLabel="Revoke Staff Manager"
        pending={revoke.pending}
        pendingLabel="Revoking…"
        onConfirm={() => void confirmRevoke()}
        onCancel={() => setRevoking(null)}
      />
    </>
  );
}

function RegisterForm({
  onRegistered,
  onRecovered,
}: {
  onRegistered: (registered: StaffManagerRegistered) => void;
  onRecovered: (manager: StaffManager) => void;
}) {
  const action = useAction();
  const [displayName, setDisplayName] = useState('');
  const [contactEmail, setContactEmail] = useState('');
  const [unconfirmedId, setUnconfirmedId] = useState<string | null>(null);
  const nameInput = useRef<HTMLInputElement>(null);

  const recover = async (registrationId: string) => {
    try {
      const { data } = await api<StaffManager>(`/staff-managers/${registrationId}`, { timeoutMs: 5_000 });
      onRecovered(data);
      setUnconfirmedId(null);
      setDisplayName('');
      setContactEmail('');
      return `${data.displayName} is registered, but its secret could not be recovered. Revoke it and register it again to get a new secret.`;
    } catch (error) {
      setUnconfirmedId(registrationId);
      throw new ApiError(
        {
          type: 'about:blank',
          title: 'Registration not confirmed.',
          status: 0,
          detail: 'The registration could not be confirmed. Check its status again before registering another Manager.',
        },
        { cause: error },
      );
    }
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (unconfirmedId !== null) {
      return;
    }
    await action.run(async () => {
      const registrationId = crypto.randomUUID();
      try {
        const { data } = await api<StaffManagerRegistered>('/staff-managers', {
          method: 'POST',
          body: { displayName, contactEmail, registrationId },
        });
        onRegistered(data);
        setDisplayName('');
        setContactEmail('');
        return `${data.displayName} is registered. Copy its secret now.`;
      } catch (error) {
        if (!isUnconfirmed(error)) {
          throw error;
        }
        return recover(registrationId);
      }
    });
  };

  return (
    <section aria-labelledby="register-manager-heading">
      <h2 id="register-manager-heading">Register a Staff Manager</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          ref={nameInput}
          label="Name"
          hint="For example the contributor's name and computer."
          value={displayName}
          maxLength={120}
          onChange={(e) => setDisplayName(e.target.value)}
          error={action.error?.fieldError('displayName')}
          required
        />
        <TextField
          label="Contact email"
          hint="Receives an email if the registration is revoked."
          type="email"
          value={contactEmail}
          maxLength={254}
          onChange={(e) => setContactEmail(e.target.value)}
          error={action.error?.fieldError('contactEmail')}
          required
        />
        {unconfirmedId === null ? (
          <PendingButton type="submit" pending={action.pending} pendingLabel="Registering…">
            Register Staff Manager
          </PendingButton>
        ) : (
          <div className="row-actions">
            <PendingButton
              type="button"
              pending={action.pending}
              pendingLabel="Checking…"
              onClick={(event) => void action.run(() => recover(unconfirmedId), event.currentTarget)}
            >
              Check registration
            </PendingButton>
            <button
              type="button"
              disabled={action.pending}
              onClick={() => {
                setUnconfirmedId(null);
                nameInput.current?.focus();
              }}
            >
              Start over
            </button>
          </div>
        )}
      </form>
    </section>
  );
}

function settlementLabel(status: StaffManager['settlementStatus']): string {
  switch (status) {
    case 'completed':
      return 'Settlement completed';
    case 'retrying':
      return 'Settlement retrying';
    case 'pending':
      return 'Settlement pending';
    default:
      return 'Settlement status unavailable';
  }
}

function Settlement({ manager, onUpdate }: { manager: StaffManager; onUpdate: (manager: StaffManager) => void }) {
  const action = useAction();
  const check = () =>
    action.run(async () => {
      const { data } = await api<StaffManager>(`/staff-managers/${manager.id}`);
      onUpdate(data);
      return `${data.displayName}: ${settlementLabel(data.settlementStatus)}.`;
    });
  return (
    <>
      <p>{settlementLabel(manager.settlementStatus)}</p>
      <PendingButton
        type="button"
        aria-label={`Check settlement for ${manager.displayName}`}
        pending={action.pending}
        pendingLabel="Checking…"
        onClick={() => void check()}
      >
        Check settlement
      </PendingButton>
    </>
  );
}

/** The secret exists only in this response; the Platform keeps a hash (research R3). */
function SecretDialog({ registered, onClose }: { registered: StaffManagerRegistered; onClose: () => void }) {
  const [copied, setCopied] = useState<'idle' | 'copying' | 'copied' | 'failed'>('idle');
  const copy = async () => {
    setCopied('copying');
    try {
      await navigator.clipboard.writeText(registered.secret);
      setCopied('copied');
    } catch {
      setCopied('failed');
    }
  };

  return (
    <Dialog title={`Secret for ${registered.displayName}`} open onClose={onClose}>
      <p>
        Copy this secret into the Staff Manager&apos;s configuration now. It is shown only once; if it is lost, revoke
        the registration and register the Manager again.
      </p>
      <TextField label="Secret" value={registered.secret} readOnly onFocus={(e) => e.target.select()} />
      <p aria-live="polite" className="hint">
        {copied === 'copied' ? 'Copied.' : ''}
      </p>
      <ErrorNotice message={copied === 'failed' ? "Copying didn't work. Select the secret and copy it." : ''} />
      <div className="dialog-actions">
        <PendingButton
          type="button"
          data-initial-focus
          pending={copied === 'copying'}
          pendingLabel="Copying…"
          onClick={() => void copy()}
        >
          Copy secret
        </PendingButton>
        <button type="button" onClick={onClose}>
          I have stored the secret
        </button>
      </div>
    </Dialog>
  );
}

type AttemptSelection = { attemptId: string; view: 'log' | 'history' };

function AttemptsDialog({ manager, onClose }: { manager: StaffManager; onClose: () => void }) {
  const list = usePagedList<ManagerAttempt>(`/staff-managers/${manager.id}/attempts`);
  const [details, setDetails] = useState<{ selection: AttemptSelection; retry: number; loaded: boolean } | null>(null);
  const openDetails = (attemptId: string, view: AttemptSelection['view']) => {
    setDetails((current) => {
      if (current?.selection.attemptId === attemptId && current.selection.view === view) {
        return current.loaded ? current : { ...current, retry: current.retry + 1 };
      }
      return { selection: { attemptId, view }, retry: 0, loaded: false };
    });
  };
  const markLoaded = (selection: AttemptSelection) => {
    setDetails((current) => (current?.selection === selection ? { ...current, loaded: true } : current));
  };

  return (
    <Dialog title={`Jobs of ${manager.displayName}`} open onClose={onClose}>
      <DataTable
        caption={`Jobs claimed by ${manager.displayName}`}
        list={list}
        rowKey={(a) => a.attemptId}
        empty="This Manager hasn't claimed any jobs yet."
        columns={[
          { header: 'Job', cell: (a) => `${jobKindLabel(a.kind)}, attempt ${a.attemptNumber}` },
          { header: 'Claimed', cell: (a) => formatDateTime(a.claimedAt) },
          {
            header: 'Progress',
            cell: (a) =>
              a.progressPercent === null || a.progressPercent === undefined ? '—' : `${a.progressPercent} %`,
          },
          { header: 'Result', cell: (a) => attemptResultLabel(a.result) },
          { header: 'Reason', cell: (a) => a.failureReason ?? '—' },
          { header: 'Trace ID', cell: (a) => <code>{a.traceId}</code> },
          {
            header: 'Diagnostics',
            cell: (a) => {
              const shown =
                details?.loaded && details.selection.attemptId === a.attemptId ? details.selection.view : null;
              return (
                <div className="row-actions">
                  {a.hasLog ? (
                    <button
                      type="button"
                      aria-current={shown === 'log' || undefined}
                      aria-disabled={shown === 'log' || undefined}
                      onClick={() => openDetails(a.attemptId, 'log')}
                    >
                      {shown === 'log' ? 'View log (shown)' : 'View log'}
                    </button>
                  ) : null}
                  <button
                    type="button"
                    aria-current={shown === 'history' || undefined}
                    aria-disabled={shown === 'history' || undefined}
                    onClick={() => openDetails(a.attemptId, 'history')}
                  >
                    {shown === 'history' ? 'History (shown)' : 'History'}
                  </button>
                </div>
              );
            },
          },
        ]}
      />
      {details === null ? null : (
        <AttemptDetails
          key={`${details.selection.attemptId}:${details.selection.view}`}
          selection={details.selection}
          retry={details.retry}
          onLoaded={markLoaded}
        />
      )}
      <div className="dialog-actions">
        <button type="button" data-initial-focus onClick={onClose}>
          Close
        </button>
      </div>
    </Dialog>
  );
}

function AttemptDetails({
  selection,
  retry,
  onLoaded,
}: {
  selection: AttemptSelection;
  retry: number;
  onLoaded: (selection: AttemptSelection) => void;
}) {
  const { attemptId, view } = selection;
  const { run, pending, error } = useAction({ reportError: false });
  const [log, setLog] = useState<string | null>(null);
  const [history, setHistory] = useState<AttemptHistory | null>(null);
  const eventsHeading = useRef<HTMLHeadingElement>(null);
  const nextPage = useRef<HTMLButtonElement>(null);
  const path = `/job-attempts/${attemptId}/${view}`;

  const readInitial = useEffectEvent(() => {
    if (log !== null || history !== null) return;
    void run(async () => {
      if (view === 'log') {
        setLog(await apiText(path));
      } else {
        setHistory((await api<AttemptHistory>(pagePath(path, null))).data);
      }
      onLoaded(selection);
    });
  });

  useEffect(() => {
    readInitial();
  }, [selection, retry]);

  useLayoutEffect(() => {
    if (pending || nextPage.current === null) return;
    if (!nextPage.current.isConnected && document.activeElement === document.body) {
      eventsHeading.current?.focus();
    }
    nextPage.current = null;
  }, [pending]);

  const loadMore = (trigger: HTMLButtonElement) => {
    if (trigger === document.activeElement) nextPage.current = trigger;
    return run(async () => {
      if (history?.nextCursor) {
        const { data } = await api<AttemptHistory>(pagePath(path, history.nextCursor));
        setHistory({ ...data, events: [...history.events, ...data.events] });
      }
    });
  };

  return (
    <section aria-label={view === 'log' ? 'Job log' : 'Attempt history'}>
      <h3>{view === 'log' ? 'Job log' : 'Attempt history'}</h3>
      <div aria-busy={pending}>
        {log === null ? null : <pre style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{log}</pre>}
        {history === null ? null : (
          <>
            <p>
              Trace ID: <code>{history.traceId}</code>
            </p>
            <p>
              {history.progress.count} progress {history.progress.count === 1 ? 'report' : 'reports'}
              {history.progress.firstAt ? `, first ${formatDateTime(history.progress.firstAt)}` : ''}
              {history.progress.lastAt ? `, last ${formatDateTime(history.progress.lastAt)}` : ''}
              {history.progress.lastPercent == null ? '' : `, last progress ${history.progress.lastPercent}%`}
            </p>
            <h4 ref={eventsHeading} tabIndex={-1}>
              Events
            </h4>
            {history.events.length === 0 ? (
              <p>No events recorded.</p>
            ) : (
              <ol>
                {history.events.map((event, index) => (
                  <li key={`${event.occurredAt}:${event.kind}:${index}`}>
                    {formatDateTime(event.occurredAt)}: {eventLabel(event.kind)}
                    {event.detail?.kind ? ` (${event.detail.kind})` : ''}
                    {event.detail?.failureReason ? `: ${event.detail.failureReason}` : ''}
                  </li>
                ))}
              </ol>
            )}
            {history.nextCursor === null ? null : (
              <PendingButton
                type="button"
                pending={pending}
                pendingLabel="Loading events…"
                onClick={(event) => void loadMore(event.currentTarget)}
              >
                Load more events
              </PendingButton>
            )}
            <h4>Rejections</h4>
            {history.rejections.length === 0 ? (
              <p>No rejections recorded.</p>
            ) : (
              <ul>
                {history.rejections.map((rejection) => (
                  <li key={rejection.errorType}>
                    {rejection.errorType}: {rejection.count} {rejection.count === 1 ? 'rejection' : 'rejections'}, first{' '}
                    {formatDateTime(rejection.firstAt)}, last {formatDateTime(rejection.lastAt)}
                  </li>
                ))}
              </ul>
            )}
          </>
        )}
      </div>
      {pending && history === null ? <p role="status">Loading…</p> : null}
      <ErrorNotice message={error?.message ?? ''} />
    </section>
  );
}

function eventLabel(kind: string): string {
  switch (kind) {
    case 'claimed':
      return 'Claimed';
    case 'upload-started':
      return 'Upload started';
    case 'upload-completed':
      return 'Upload completed';
    case 'expired':
      return 'Claim expired';
    case 'outcome':
      return 'Outcome reported';
    default:
      return 'Other event';
  }
}
