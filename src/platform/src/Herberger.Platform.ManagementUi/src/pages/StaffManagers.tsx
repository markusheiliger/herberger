import { useEffect, useRef, useState, type FormEvent, type RefObject } from 'react';
import { api, UnconfirmedMutation } from '../api/client';
import { withRequestDeadline } from '../api/requestDeadline';
import type { ManagerAttempt, StaffManager, StaffManagerRegistered } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { attemptResultLabel, formatDateTime, jobKindLabel, managerStatusLabel } from '../format';

const managerKey = (manager: StaffManager) => manager.id;

/**
 * Staff Manager registrations (FR-010): register a trusted contributor's Manager, show its secret once, see the
 * jobs it claimed, and revoke it.
 */
export function StaffManagers() {
  const list = usePagedList('/staff-managers', { key: managerKey });
  const [secret, setSecret] = useState<StaffManagerRegistered | null>(null);
  const [recovered, setRecovered] = useState<StaffManager | null>(null);
  const [revoking, setRevoking] = useState<StaffManager | null>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);
  const registerButton = useRef<HTMLButtonElement>(null);
  const [inspecting, setInspecting] = useState<StaffManager | null>(null);
  const revoke = useAction();
  const notify = useNotify();
  const [unconfirmed, setUnconfirmed] = useState(new Set<string>());
  const [checking, setChecking] = useState(new Set<string>());
  const checks = useRef(new Map<string, AbortController>());

  useEffect(() => {
    const active = checks.current;
    return () => {
      for (const request of active.values()) request.abort();
      active.clear();
    };
  }, []);

  const revokedMessage = (manager: StaffManager) =>
    `${manager.displayName} lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.`;

  const checkRevocation = async (manager: StaffManager) => {
    if (checks.current.has(manager.id)) return;
    const controller = new AbortController();
    checks.current.set(manager.id, controller);
    setChecking((current) => new Set(current).add(manager.id));
    try {
      const { data } = await withRequestDeadline(
        (signal) => api<StaffManager>(`/staff-managers/${manager.id}`, { signal }),
        controller,
        new Error('Checking the registration timed out.'),
      );
      list.replace(data, managerKey);
      setUnconfirmed((current) => {
        const next = new Set(current);
        next.delete(manager.id);
        return next;
      });
      if (data.status === 'revoked') {
        setRecovered((current) => (current?.id === data.id ? null : current));
        notify('success', revokedMessage(manager));
      } else {
        notify(
          'error',
          `${manager.displayName} is still active. The current registration does not confirm revocation. Review it before trying again.`,
        );
      }
    } catch {
      if (!checks.current.has(manager.id)) return;
      setUnconfirmed((current) => new Set(current).add(manager.id));
      notify(
        'error',
        `Revocation of ${manager.displayName} could not be confirmed. Use Check registration to try again. Do not repeat the revocation until its status is known.`,
      );
    } finally {
      checks.current.delete(manager.id);
      setChecking((current) => {
        const next = new Set(current);
        next.delete(manager.id);
        return next;
      });
    }
  };

  const confirmRevoke = async () => {
    const manager = revoking;
    if (manager === null) {
      return;
    }
    await revoke.run(async () => {
      try {
        const { data } = await api<StaffManager>(`/staff-managers/${manager.id}/revoke`, { method: 'POST' });
        list.replace(data, managerKey);
        setRecovered((current) => (current?.id === data.id ? null : current));
        return revokedMessage(manager);
      } catch (error) {
        if (!(error instanceof UnconfirmedMutation)) throw error;
        await checkRevocation(manager);
      }
    });
  };

  return (
    <>
      <PageTitle title="Staff Managers" />
      <p>
        Staff Managers are computers of trusted contributors that run processing jobs for the club. They see only the
        jobs they claim, never members, teams or other club data.
      </p>
      <RegisterForm
        submitButton={registerButton}
        onRecovered={(manager) => {
          list.prepend(manager);
          setRecovered(manager.status === 'active' ? manager : null);
        }}
        onRegistered={(registered) => {
          list.prepend({ ...registered, revokedAt: null, lastSeenAt: null });
          setSecret(registered);
        }}
      />
      {recovered !== null && (
        <p>
          The secret for the recovered registration of {recovered.displayName} ({recovered.contactEmail}) was not
          received. Revoke it before registering a replacement.{' '}
          <button
            type="button"
            className="danger"
            onClick={() => {
              if (unconfirmed.has(recovered.id)) {
                void checkRevocation(recovered);
              } else {
                setRevoking(recovered);
              }
            }}
            disabled={checking.has(recovered.id)}
          >
            {checking.has(recovered.id)
              ? 'Checking registration…'
              : unconfirmed.has(recovered.id)
                ? 'Check recovered registration'
                : 'Revoke recovered registration'}
          </button>
        </p>
      )}
      <h2 ref={listHeading} tabIndex={-1}>
        All registrations
      </h2>
      <DataTable
        caption="Staff Manager registrations"
        list={list}
        rowKey={managerKey}
        empty="No Staff Manager is registered yet. Register one with the form above."
        columns={[
          { header: 'Name', cell: (m) => m.displayName },
          { header: 'Contact email', cell: (m) => m.contactEmail },
          { header: 'Status', cell: (m) => managerStatusLabel(m.status) },
          { header: 'Attempt settlement', cell: (m) => <AttemptSettlement manager={m} /> },
          { header: 'Last seen', cell: (m) => (m.lastSeenAt ? formatDateTime(m.lastSeenAt) : 'Not yet') },
          { header: 'Registered', cell: (m) => formatDateTime(m.registeredAt) },
          {
            header: 'Actions',
            cell: (m) => (
              <div className="row-actions">
                <button type="button" aria-label={`Show jobs of ${m.displayName}`} onClick={() => setInspecting(m)}>
                  Show jobs
                </button>
                {unconfirmed.has(m.id) ? (
                  <PendingButton
                    type="button"
                    pending={checking.has(m.id)}
                    pendingLabel="Checking registration…"
                    aria-label={`Check registration: ${m.displayName}`}
                    onClick={(event) => {
                      const button = event.currentTarget;
                      void checkRevocation(m).then(() => {
                        if (!button.isConnected && document.activeElement === document.body)
                          listHeading.current?.focus();
                      });
                    }}
                  >
                    Check registration
                  </PendingButton>
                ) : m.status === 'active' ? (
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
      {secret === null ? null : (
        <SecretDialog
          registered={secret}
          onClose={() => setSecret(null)}
          focusFallback={listHeading}
          focusOpener={registerButton}
        />
      )}
      {inspecting === null ? null : (
        <AttemptsDialog manager={inspecting} onClose={() => setInspecting(null)} focusFallback={listHeading} />
      )}
      <ConfirmDialog
        open={revoking !== null}
        focusFallback={listHeading}
        title="Revoke Staff Manager"
        message={`Revoke ${revoking?.displayName ?? ''}? Its secret and job credentials stop working at once. Open job attempts will be closed in the background, and a revocation email will be queued for ${revoking?.contactEmail ?? ''}. This can't be undone; register it again to continue.`}
        confirmLabel="Revoke"
        pendingLabel="Revoking…"
        onConfirm={confirmRevoke}
        onCancel={() => setRevoking(null)}
      />
    </>
  );
}

function AttemptSettlement({ manager }: { manager: StaffManager }) {
  const [observed, setObserved] = useState<StaffManager['settlementStatus']>();
  const [refreshError, setRefreshError] = useState<'timeout' | 'unavailable'>();
  const status = observed ?? manager.settlementStatus;
  const checking = status === 'pending' || status === 'retrying';
  const { id } = manager;
  useEffect(() => {
    if (!checking) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    let active: AbortController | undefined;
    const refresh = async () => {
      const request = new AbortController();
      active = request;
      const deadline = setTimeout(() => request.abort(), 5000);
      try {
        const { data } = await api<StaffManager>(`/staff-managers/${id}`, { signal: request.signal });
        if (stopped) return;
        setObserved(data.settlementStatus);
        setRefreshError(undefined);
        if (data.settlementStatus === 'completed') return;
      } catch {
        if (stopped) return;
        setRefreshError(request.signal.aborted ? 'timeout' : 'unavailable');
      } finally {
        clearTimeout(deadline);
        active = undefined;
      }
      timer = setTimeout(() => void refresh(), 1000);
    };
    timer = setTimeout(() => void refresh(), 1000);
    return () => {
      stopped = true;
      clearTimeout(timer);
      active?.abort();
    };
  }, [checking, id]);

  const label =
    status === 'pending'
      ? 'Closing open attempts.'
      : status === 'retrying'
        ? 'Closing attempts failed. The Platform will retry automatically.'
        : status === 'completed'
          ? 'All open attempts closed.'
          : '—';
  return (
    <span aria-live="polite">
      {label}
      {refreshError === 'timeout'
        ? ' The settlement status check timed out. Access remains revoked. Checking again automatically.'
        : refreshError === 'unavailable'
          ? ' Could not refresh settlement status. Checking again automatically.'
          : null}
    </span>
  );
}

function RegisterForm({
  onRegistered,
  onRecovered,
  submitButton,
}: {
  onRegistered: (registered: StaffManagerRegistered) => void;
  onRecovered: (manager: StaffManager) => void;
  submitButton: RefObject<HTMLButtonElement | null>;
}) {
  const action = useAction();
  const notify = useNotify();
  const [displayName, setDisplayName] = useState('');
  const [contactEmail, setContactEmail] = useState('');
  const [unconfirmedId, setUnconfirmedId] = useState<string | null>(null);
  const checkRequest = useRef<AbortController | null>(null);
  const [checking, setChecking] = useState(false);

  useEffect(
    () => () => {
      const active = checkRequest.current;
      checkRequest.current = null;
      active?.abort();
    },
    [],
  );

  const resetFields = () => {
    setDisplayName('');
    setContactEmail('');
  };

  const checkRegistration = async (id: string) => {
    if (checkRequest.current !== null) return;
    const controller = new AbortController();
    checkRequest.current = controller;
    setChecking(true);
    try {
      const { data } = await withRequestDeadline(
        (signal) => api<StaffManager>(`/staff-managers/${id}`, { signal }),
        controller,
        new Error('Checking the registration timed out.'),
      );
      onRecovered(data);
      setUnconfirmedId(null);
      resetFields();
      notify(
        'error',
        data.status === 'revoked'
          ? `${data.displayName} was registered and has already been revoked. Register a replacement to get a new secret.`
          : `${data.displayName} was registered, but its one-time secret was not received. Use Revoke recovered registration, then register a replacement.`,
      );
    } catch {
      if (checkRequest.current !== controller) return;
      notify(
        'error',
        'Registration could not be confirmed. Use Check new registration to try again. Do not register a replacement until its status is known.',
      );
    } finally {
      if (checkRequest.current === controller) {
        checkRequest.current = null;
        setChecking(false);
      }
    }
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (action.pending || unconfirmedId !== null) return;
    await action.run(async () => {
      const registrationId = crypto.randomUUID();
      try {
        const { data } = await api<StaffManagerRegistered>('/staff-managers', {
          method: 'POST',
          body: { displayName, contactEmail, registrationId },
        });
        onRegistered(data);
        resetFields();
        return `${data.displayName} is registered. Copy its secret now.`;
      } catch (error) {
        if (!(error instanceof UnconfirmedMutation)) throw error;
        setUnconfirmedId(registrationId);
        await checkRegistration(registrationId);
      }
    });
  };

  return (
    <section aria-labelledby="register-manager-heading">
      <h2 id="register-manager-heading">Register a Staff Manager</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Name"
          hint="For example the contributor's name and computer."
          value={displayName}
          maxLength={120}
          readOnly={action.pending || unconfirmedId !== null}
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
          readOnly={action.pending || unconfirmedId !== null}
          onChange={(e) => setContactEmail(e.target.value)}
          error={action.error?.fieldError('contactEmail')}
          required
        />
        <PendingButton
          ref={submitButton}
          type="submit"
          pending={action.pending && unconfirmedId === null}
          aria-disabled={unconfirmedId !== null}
          pendingLabel="Registering…"
        >
          Register Staff Manager
        </PendingButton>
        {unconfirmedId !== null && (
          <PendingButton
            type="button"
            pending={checking}
            pendingLabel="Checking registration…"
            onClick={(event) => {
              const button = event.currentTarget;
              void checkRegistration(unconfirmedId).then(() => {
                if (!button.isConnected && document.activeElement === document.body) submitButton.current?.focus();
              });
            }}
          >
            Check new registration
          </PendingButton>
        )}
      </form>
    </section>
  );
}

/** The secret exists only in this response; the Platform keeps a hash (research R3). */
function SecretDialog({
  registered,
  ...dialog
}: StaffDialogProps & { registered: StaffManagerRegistered; focusOpener: RefObject<HTMLButtonElement | null> }) {
  const [copied, setCopied] = useState<'idle' | 'copying' | 'copied' | 'failed'>('idle');
  const copying = useRef(false);
  const copy = async () => {
    if (copying.current) return;
    copying.current = true;
    setCopied('copying');
    try {
      await navigator.clipboard.writeText(registered.secret);
      setCopied('copied');
    } catch {
      setCopied('failed');
    } finally {
      copying.current = false;
    }
  };

  return (
    <Dialog title={`Secret for ${registered.displayName}`} open {...dialog}>
      <p>
        Copy this secret into the Staff Manager&apos;s configuration now. It is shown only once; if it is lost, revoke
        the registration and register the Manager again.
      </p>
      <TextField label="Secret" value={registered.secret} readOnly onFocus={(e) => e.target.select()} />
      <p role="status" className="hint">
        {copied === 'copied'
          ? 'Copied.'
          : copied === 'failed'
            ? "Copying didn't work. Select the secret and copy it."
            : copied === 'copying'
              ? 'Copying secret.'
              : ''}
      </p>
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
        <button type="button" onClick={dialog.onClose}>
          I have stored the secret
        </button>
      </div>
    </Dialog>
  );
}

const attemptKey = (attempt: ManagerAttempt) => attempt.id;

interface StaffDialogProps {
  onClose: () => void;
  focusFallback: RefObject<HTMLHeadingElement | null>;
}

function AttemptsDialog({ manager, ...dialog }: StaffDialogProps & { manager: StaffManager }) {
  const list = usePagedList(`/staff-managers/${manager.id}/attempts`, { key: attemptKey, live: true });
  return (
    <Dialog title={`Jobs of ${manager.displayName}`} open {...dialog}>
      <DataTable
        caption={`Jobs claimed by ${manager.displayName}`}
        list={list}
        rowKey={attemptKey}
        empty="This Manager hasn't claimed any jobs yet."
        columns={[
          { header: 'Job', cell: (a) => `${jobKindLabel(a.jobKind)}, attempt ${a.attemptNumber}` },
          { header: 'Claimed', cell: (a) => formatDateTime(a.claimedAt) },
          {
            header: 'Progress',
            cell: (a) =>
              a.progressPercent === null || a.progressPercent === undefined ? '—' : `${a.progressPercent} %`,
          },
          { header: 'Result', cell: (a) => attemptResultLabel(a.result) },
          { header: 'Reason', cell: (a) => a.failureReason ?? '—' },
        ]}
      />
      <div className="dialog-actions">
        <button type="button" data-initial-focus onClick={dialog.onClose}>
          Close
        </button>
      </div>
    </Dialog>
  );
}
