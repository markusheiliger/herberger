import { useEffect, useLayoutEffect, useRef, useState, type FormEvent, type RefObject } from 'react';
import { api, isAccessDenial, isMutationAccessDenial, UnconfirmedMutation, type ApiError } from '../api/client';
import { boundedRequest } from '../api/boundedRequest';
import type { ManagerAttempt, StaffManager, StaffManagerRegistered } from '../api/types';
import { AccessDeniedNotice } from '../components/AccessDeniedNotice';
import { CreationButtons } from '../components/CreationButtons';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { FeedbackRegion, ModalFeedback, useNoticeActions, useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { useCreation } from '../components/useCreation';
import { usePagedList } from '../components/usePagedList';
import { attemptResultLabel, formatDateTime, jobKindLabel, managerStatusLabel } from '../format';

const managerKey = (manager: StaffManager) => manager.id;

type RevocationDenial = { error: ApiError; during: 'submission' | 'check' };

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
  const revoke = useAction({ isDenied: list.isDenied });
  const { notify, begin } = useNoticeActions();
  const [unconfirmed, setUnconfirmed] = useState(new Map<string, RevocationDenial | null>());
  const [checking, setChecking] = useState(new Set<string>());
  const checks = useRef(new Map<string, AbortController>());
  const checkedControl = useRef<HTMLButtonElement | null>(null);

  if (list.accessDenied) {
    if (secret !== null) setSecret(null);
    if (recovered !== null) setRecovered(null);
    if (revoking !== null) setRevoking(null);
    if (inspecting !== null) setInspecting(null);
  }

  useEffect(() => {
    const active = checks.current;
    return () => {
      for (const request of active.values()) request.abort();
      active.clear();
    };
  }, []);

  useLayoutEffect(() => {
    const control = checkedControl.current;
    checkedControl.current = null;
    if (control !== null && !control.isConnected && document.activeElement === document.body) {
      listHeading.current?.focus();
    }
  }, [unconfirmed]);

  const revokedMessage = (manager: StaffManager) =>
    `${manager.displayName} lost access immediately. Open job attempts will be closed in the background. The revocation email is queued.`;

  const checkRevocation = async (manager: StaffManager, checkButton?: HTMLButtonElement) => {
    if (list.isDenied() || checks.current.has(manager.id) || unconfirmed.get(manager.id)) return;
    if (checkButton !== undefined) begin();
    const controller = new AbortController();
    checks.current.set(manager.id, controller);
    setChecking((current) => new Set(current).add(manager.id));
    try {
      const { data } = await boundedRequest<StaffManager>(
        `/staff-managers/${manager.id}`,
        controller,
        new Error('Checking the registration timed out.'),
      );
      if (list.isDenied()) return;
      if (data.status === 'active' && checkButton !== undefined && document.activeElement === checkButton) {
        checkedControl.current = checkButton;
      }
      list.replace(data, managerKey);
      setUnconfirmed((current) => {
        const next = new Map(current);
        next.delete(manager.id);
        return next;
      });
      if (data.status === 'revoked') {
        if (document.activeElement === checkButton) listHeading.current?.focus();
        setRecovered((current) => (current?.id === data.id ? null : current));
        notify('success', revokedMessage(manager));
      } else {
        notify(
          'error',
          `${manager.displayName} is still active. The current registration does not confirm revocation. Review it before trying again.`,
        );
      }
    } catch (error) {
      if (list.isDenied() || !checks.current.has(manager.id)) return;
      const denial = isAccessDenial(error) ? { error, during: 'check' as const } : null;
      setUnconfirmed((current) => new Map(current).set(manager.id, denial));
      if (denial !== null) {
        if (document.activeElement === checkButton) listHeading.current?.focus();
        return;
      }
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
    if (list.isDenied() || manager === null || unconfirmed.has(manager.id)) {
      return;
    }
    await revoke.run(async () => {
      try {
        const { data } = await api<StaffManager>(`/staff-managers/${manager.id}/revoke`, { method: 'POST' });
        if (list.isDenied()) return;
        list.replace(data, managerKey);
        setRecovered((current) => (current?.id === data.id ? null : current));
        return revokedMessage(manager);
      } catch (error) {
        if (list.isDenied()) return;
        if (error instanceof UnconfirmedMutation) {
          await checkRevocation(manager);
        } else if (isMutationAccessDenial(error)) {
          setUnconfirmed((current) => new Map(current).set(manager.id, { error, during: 'submission' }));
        } else {
          throw error;
        }
      }
    });
  };

  const recoveredDenial = recovered === null ? null : (unconfirmed.get(recovered.id) ?? null);

  return (
    <>
      <PageTitle title="Staff Managers" />
      <p>
        Staff Managers are trusted contributors' programs. They discover available jobs, claim them and supervise the
        containers that do the processing. Discovery shows only the information needed to claim a job, not job inputs or
        other club data.
      </p>
      <RegisterForm
        submitButton={registerButton}
        isDenied={list.isDenied}
        blocked={list.accessDenied === true}
        onRecovered={(manager) => {
          list.prepend(manager);
          setRecovered(manager.status === 'active' ? manager : null);
        }}
        onRegistered={(registered) => {
          list.prepend({ ...registered, revokedAt: null, lastSeenAt: null });
          setSecret(registered);
        }}
      />
      {recoveredDenial !== null ? (
        <AccessDeniedNotice
          error={recoveredDenial.error}
          resource="the recovered registration"
          context={
            recoveredDenial.during === 'submission'
              ? 'Revocation was denied.'
              : 'Revocation of the recovered registration could not be confirmed.'
          }
        />
      ) : (
        recovered !== null && (
          <p>
            The secret for the recovered registration of {recovered.displayName} ({recovered.contactEmail}) was not
            received. Revoke it before registering a replacement.{' '}
            <PendingButton
              type="button"
              className="danger"
              pending={checking.has(recovered.id)}
              pendingLabel="Checking registration…"
              pendingAnnouncement="Checking recovered registration…"
              onClick={(event) => {
                if (unconfirmed.has(recovered.id)) {
                  void checkRevocation(recovered, event.currentTarget);
                } else {
                  setRevoking(recovered);
                }
              }}
            >
              {unconfirmed.has(recovered.id) ? 'Check recovered registration' : 'Revoke recovered registration'}
            </PendingButton>
          </p>
        )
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
            cell: (m) => {
              const denial = unconfirmed.get(m.id);
              return (
                <div className="row-actions">
                  <button type="button" aria-label={`Show jobs of ${m.displayName}`} onClick={() => setInspecting(m)}>
                    Show jobs
                  </button>
                  {denial ? (
                    recovered?.id === m.id ? (
                      <span>{denial.during === 'submission' ? 'Revocation denied.' : 'Revocation not confirmed.'}</span>
                    ) : (
                      <AccessDeniedNotice
                        error={denial.error}
                        resource="the current registration"
                        context={
                          denial.during === 'submission'
                            ? 'Revocation was denied.'
                            : `Revocation of ${m.displayName} could not be confirmed.`
                        }
                      />
                    )
                  ) : unconfirmed.has(m.id) ? (
                    <PendingButton
                      type="button"
                      pending={checking.has(m.id)}
                      pendingLabel="Checking registration…"
                      pendingAnnouncement={
                        m.id === recovered?.id ? undefined : `Checking registration: ${m.displayName}.`
                      }
                      nameSuffix={`: ${m.displayName}`}
                      onClick={(event) => void checkRevocation(m, event.currentTarget)}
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
              );
            },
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
      {revoking !== null && (
        <ConfirmDialog
          open
          focusFallback={listHeading}
          title="Revoke Staff Manager"
          message={`Revoke ${revoking.displayName}? Its secret and job credentials stop working at once. Open job attempts will be closed in the background, and a revocation email will be queued for ${revoking.contactEmail}. This can't be undone; register it again to continue.`}
          confirmLabel="Revoke"
          pendingLabel="Revoking…"
          onConfirm={confirmRevoke}
          onCancel={() => setRevoking(null)}
        />
      )}
    </>
  );
}

function AttemptSettlement({ manager }: { manager: StaffManager }) {
  const [observed, setObserved] = useState<StaffManager['settlementStatus']>();
  const [refreshError, setRefreshError] = useState<'timeout' | 'unavailable'>();
  const [denial, setDenial] = useState<ApiError>();
  const status = observed ?? manager.settlementStatus;
  const checking = denial === undefined && (status === 'pending' || status === 'retrying');
  const { id } = manager;
  useEffect(() => {
    if (!checking) return;
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    let active: AbortController | undefined;
    const refresh = async () => {
      const request = new AbortController();
      active = request;
      try {
        const { data } = await boundedRequest<StaffManager>(`/staff-managers/${id}`, request);
        if (stopped) return;
        setObserved(data.settlementStatus);
        setRefreshError(undefined);
        if (data.settlementStatus === 'completed') return;
      } catch (error) {
        if (stopped) return;
        if (isAccessDenial(error)) {
          setDenial(error);
          return;
        }
        setRefreshError(request.signal.aborted ? 'timeout' : 'unavailable');
      } finally {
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

  if (denial !== undefined)
    return <AccessDeniedNotice error={denial} resource="attempt settlement status" modalLabel={manager.displayName} />;

  const progress =
    status === 'pending' ? 'Closing open attempts.' : status === 'completed' ? 'All open attempts closed.' : '';
  const retry = status === 'retrying' ? 'Closing attempts failed. The Platform will retry automatically.' : '';
  const refreshFailure =
    refreshError === 'timeout'
      ? 'The settlement status check timed out. Access remains revoked. Checking again automatically.'
      : refreshError === 'unavailable'
        ? 'Could not refresh settlement status. Checking again automatically.'
        : '';

  return (
    <>
      <span aria-live="polite">{progress}</span>
      {status === undefined || status === null ? '—' : null}
      <span aria-live="assertive">{retry}</span> <span aria-live="assertive">{refreshFailure}</span>
      <ModalFeedback>
        <FeedbackRegion
          results={status === 'completed' ? [{ key: id, message: `${manager.displayName}: ${progress}` }] : []}
        >
          {status === 'pending' && (
            <p>
              {manager.displayName}: {progress}
            </p>
          )}
        </FeedbackRegion>
        <FeedbackRegion
          error
          showRetained
          results={[
            ...(retry ? [{ key: 'retry', message: `${manager.displayName}: ${retry}` }] : []),
            ...(refreshFailure ? [{ key: 'refresh', message: `${manager.displayName}: ${refreshFailure}` }] : []),
          ]}
        />
      </ModalFeedback>
    </>
  );
}

function RegisterForm({
  onRegistered,
  onRecovered,
  submitButton,
  isDenied,
  blocked,
}: {
  onRegistered: (registered: StaffManagerRegistered) => void;
  onRecovered: (manager: StaffManager) => void;
  submitButton: RefObject<HTMLButtonElement | null>;
  isDenied: () => boolean;
  blocked: boolean;
}) {
  const notify = useNotify();
  const [displayName, setDisplayName] = useState('');
  const [contactEmail, setContactEmail] = useState('');

  const resetFields = () => {
    setDisplayName('');
    setContactEmail('');
  };

  const action = useCreation<{ displayName: string; contactEmail: string }, StaffManager, StaffManagerRegistered>({
    path: '/staff-managers',
    draft: { displayName, contactEmail },
    idField: 'registrationId',
    lookup: async (id, read) => (await read<StaffManager>(`/staff-managers/${id}`)).data,
    unavailable: 'Registration could not be confirmed. Use Check new registration to try again.',
    isDenied,
    onCreated: (data) => {
      onRegistered(data);
      resetFields();
      return `${data.displayName} is registered. Copy its secret now.`;
    },
    onRecovered: (data) => {
      onRecovered(data);
      resetFields();
      notify(
        'error',
        data.status === 'revoked'
          ? `${data.displayName} was registered and has already been revoked. Register a replacement to get a new secret.`
          : `${data.displayName} was registered, but its one-time secret was not received. Use Revoke recovered registration, then register a replacement.`,
      );
      return undefined;
    },
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    action.submit();
  };

  return (
    <section aria-labelledby="register-manager-heading">
      <h2 id="register-manager-heading">Register a Staff Manager</h2>
      <form onSubmit={submit} noValidate>
        <TextField
          label="Name"
          hint="For example the contributor's name and computer."
          value={displayName}
          maxLength={120}
          readOnly={action.pending || action.unconfirmed}
          onChange={(e) => {
            action.editField('displayName', e.target.value);
            setDisplayName(e.target.value);
          }}
          error={action.fieldErrors.get('displayName')}
          required
        />
        <TextField
          label="Contact email"
          hint="Receives an email if the registration is revoked."
          type="email"
          value={contactEmail}
          maxLength={254}
          readOnly={action.pending || action.unconfirmed}
          onChange={(e) => {
            action.editField('contactEmail', e.target.value);
            setContactEmail(e.target.value);
          }}
          error={action.fieldErrors.get('contactEmail')}
          required
        />
        <CreationButtons
          action={action}
          blocked={blocked}
          submitRef={submitButton}
          submitLabel="Register Staff Manager"
          pendingLabel="Registering…"
          checkLabel="Check new registration"
          checkingLabel="Checking registration…"
          retryLabel="Retry registration"
        />
      </form>
    </section>
  );
}

/** The secret exists only in this response; the Platform keeps a hash (research R3). */
function SecretDialog({
  registered,
  ...dialog
}: StaffDialogProps & { registered: StaffManagerRegistered; focusOpener: RefObject<HTMLButtonElement | null> }) {
  const [copied, setCopied] = useState<'idle' | 'copying' | 'copied' | 'failed' | 'unconfirmed'>('idle');
  const [writeOutstanding, setWriteOutstanding] = useState(false);
  const copying = useRef(false);

  useEffect(() => {
    if (copied !== 'copying') return;
    const timer = setTimeout(() => setCopied('unconfirmed'), 5000);
    return () => clearTimeout(timer);
  }, [copied]);

  const copy = async () => {
    if (copying.current) return;
    copying.current = true;
    setWriteOutstanding(true);
    setCopied('copying');
    // Let pending feedback replace the previous notice for a frame before announcing another result.
    const pendingPaint = new Promise<void>((resolve) => {
      const fallback = setTimeout(resolve, 250); // Animation frames may be suspended in a background tab.
      requestAnimationFrame(() =>
        requestAnimationFrame(() => {
          clearTimeout(fallback);
          resolve();
        }),
      );
    });
    let result: 'copied' | 'failed' = 'copied';
    try {
      await navigator.clipboard.writeText(registered.secret);
    } catch {
      result = 'failed';
    }
    await pendingPaint;
    setCopied((current) => (current === 'copying' ? result : current));
    copying.current = false;
    setWriteOutstanding(false);
  };

  return (
    <Dialog title={`Secret for ${registered.displayName}`} open {...dialog}>
      <p>
        Copy this secret into the Staff Manager&apos;s configuration now. It is shown only once; if it is lost, revoke
        the registration and register the Manager again.
      </p>
      <TextField label="Secret" value={registered.secret} readOnly onFocus={(e) => e.target.select()} />
      <p role="status" className="hint">
        {copied === 'copied' ? 'Copied.' : copied === 'copying' ? 'Copying secret.' : ''}
      </p>
      <p role="alert" className="hint">
        {copied === 'unconfirmed'
          ? 'Copying could not be confirmed. Select the secret and copy it manually.'
          : copied === 'failed'
            ? "Copying didn't work. Select the secret and copy it."
            : ''}
      </p>
      <div className="dialog-actions">
        <PendingButton
          type="button"
          data-initial-focus
          pending={copied === 'copying'}
          pendingLabel="Copying…"
          aria-disabled={writeOutstanding}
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
    <Dialog title={list.accessDenied ? 'Job history' : `Jobs of ${manager.displayName}`} open {...dialog}>
      <DataTable
        caption={`Jobs claimed by ${manager.displayName}`}
        list={list}
        rowKey={attemptKey}
        empty="This Staff Manager hasn't claimed any jobs yet. Jobs appear here after it claims work."
        preserveRowFocus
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
