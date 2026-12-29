import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '../api/client';
import type { ManagerAttempt, StaffManager, StaffManagerRegistered } from '../api/types';
import { CreationRecovery } from '../components/CreationRecovery';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { attemptResultLabel, formatDateTime, jobKindLabel, managerStatusLabel } from '../format';
import { reconcileMutation } from '../operations/reconcileMutation';
import { useCreation } from '../operations/useCreation';

const settlementLabels = {
  pending: 'Closing open attempts',
  retrying: 'Retrying settlement',
  completed: 'Settlement complete',
};

/**
 * Staff Manager registrations (FR-010): register a trusted contributor's Manager, show its secret once, see the
 * jobs it claimed, and revoke it.
 */
export function StaffManagers() {
  const list = usePagedList<StaffManager>('/staff-managers', 'Staff Manager registrations');
  const [secret, setSecret] = useState<StaffManagerRegistered | null>(null);
  const [revoking, setRevoking] = useState<StaffManager | null>(null);
  const [inspecting, setInspecting] = useState<StaffManager | null>(null);
  const revoke = useAction();
  const check = useAction();
  const [checking, setChecking] = useState<ReadonlySet<string>>(new Set());
  const settlementResult = useId();
  const [focusSettlement, setFocusSettlement] = useState<string | null>(null);

  useEffect(() => {
    if (focusSettlement !== null) {
      document.getElementById(focusSettlement)?.focus();
    }
  }, [focusSettlement]);

  const checkSettlement = async (manager: StaffManager, button: HTMLButtonElement) => {
    setChecking((ids) => new Set(ids).add(manager.id));
    await check.run(async () => {
      const { data } = await api<StaffManager>(`/staff-managers/${manager.id}`);
      list.replace(data, (m) => m.id);
      if (data.settlementStatus === 'completed' && button === document.activeElement) {
        setFocusSettlement(`${settlementResult}-${manager.id}`);
      }
      return `${manager.displayName}: ${data.settlementStatus ? settlementLabels[data.settlementStatus] : 'No settlement in progress'}.`;
    }, `Check settlement for ${manager.displayName}`);
    setChecking((ids) => {
      const next = new Set(ids);
      next.delete(manager.id);
      return next;
    });
  };

  const confirmRevoke = async () => {
    const manager = revoking;
    if (manager === null) {
      return;
    }
    await revoke.run(async () => {
      const path = `/staff-managers/${manager.id}`;
      const data = await reconcileMutation(
        async () => (await api<StaffManager>(`${path}/revoke`, { method: 'POST' })).data,
        path,
        (current) => current.id === manager.id && current.status === 'revoked',
      );
      list.replace(data, (m) => m.id);
      return `${manager.displayName} is revoked. Closing its open attempts and emailing its contact were queued.`;
    }, `Revoke ${manager.displayName}`);
    setRevoking(null);
  };

  return (
    <>
      <PageTitle title="Staff Managers" />
      <p>
        Trusted contributors run a Staff Manager program to claim jobs for the club. Staff Containers do the processing.
        Before claiming work, Staff Managers see only limited details about available jobs: the job ID, kind, resource
        needs and next attempt number. A Staff Container can access only the inputs for its claimed job. Staff cannot
        browse members, teams or unrelated club data.
      </p>
      <RegisterForm onRegistered={(registered) => list.prepend(registered)} onSecret={setSecret} />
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
            header: 'Attempt settlement',
            cell: (m) => (
              <span id={`${settlementResult}-${m.id}`} tabIndex={-1}>
                {m.settlementStatus ? settlementLabels[m.settlementStatus] : '—'}
              </span>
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
                ) : m.settlementStatus !== 'completed' ? (
                  <PendingButton
                    type="button"
                    pending={checking.has(m.id)}
                    pendingLabel="Checking…"
                    onClick={(event) => void checkSettlement(m, event.currentTarget)}
                  >
                    Check settlement
                  </PendingButton>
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
        message={`Revoke ${revoking?.displayName ?? ''}? Its secret stops working at once. The Platform closes its open attempts in the background and queues an email to ${revoking?.contactEmail ?? ''}. This can't be undone; register it again to continue.`}
        confirmLabel="Revoke"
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
  onSecret,
}: {
  onRegistered: (registered: StaffManager) => void;
  onSecret: (registered: StaffManagerRegistered) => void;
}) {
  const [displayName, setDisplayName] = useState('');
  const [contactEmail, setContactEmail] = useState('');
  const revision = useRef(0);
  const submittedRevision = useRef(0);
  const action = useCreation<{ displayName: string; contactEmail: string }, StaffManager & { secret?: string }>(
    '/staff-managers',
    (id) => `/staff-managers/${id}`,
    ({ secret, ...registered }) => {
      onRegistered(registered);
      if (submittedRevision.current === revision.current) {
        setDisplayName('');
        setContactEmail('');
      }
      if (secret !== undefined) {
        onSecret({ ...registered, secret });
        return `${registered.displayName} is registered. Copy its secret now.`;
      }
      return `${registered.displayName} is registered, but its secret cannot be recovered. Revoke this registration and register a replacement.`;
    },
    ({ displayName: name }) => `Register Staff Manager ${name}`.trimEnd(),
    'registrationId',
  );

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!action.pending && !action.unconfirmed) {
      submittedRevision.current = revision.current;
      await action.create({ displayName, contactEmail });
    }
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
          onChange={(e) => {
            revision.current++;
            setDisplayName(e.target.value);
          }}
          error={
            action.submittedValues?.displayName === displayName ? action.error?.fieldError('displayName') : undefined
          }
          required
        />
        <TextField
          label="Contact email"
          hint="Receives an email if the registration is revoked."
          type="email"
          value={contactEmail}
          maxLength={254}
          onChange={(e) => {
            revision.current++;
            setContactEmail(e.target.value);
          }}
          error={
            action.submittedValues?.contactEmail === contactEmail ? action.error?.fieldError('contactEmail') : undefined
          }
          required
        />
        <PendingButton type="submit" pending={action.pending} disabled={action.unconfirmed} pendingLabel="Registering…">
          Register Staff Manager
        </PendingButton>
      </form>
      <CreationRecovery {...action} />
    </section>
  );
}

/** The secret exists only in this response; the Platform keeps a hash (research R3). */
function SecretDialog({ registered, onClose }: { registered: StaffManagerRegistered; onClose: () => void }) {
  const copy = useAction();
  const [copied, setCopied] = useState(false);
  const copySecret = () =>
    copy.run(async () => {
      setCopied(false);
      try {
        await navigator.clipboard.writeText(registered.secret);
      } catch {
        throw new ApiError({
          type: 'about:blank',
          status: 0,
          title: 'Copying did not work.',
          detail:
            "Copying didn't work. If the secret is still visible, select it and copy it manually; otherwise revoke this registration and register a replacement.",
        });
      }
      setCopied(true);
      return `Copied the secret for ${registered.displayName}.`;
    }, `Copy secret for ${registered.displayName}`);

  return (
    <Dialog title={`Secret for ${registered.displayName}`} open onClose={onClose}>
      <p>
        Copy this secret into the Staff Manager&apos;s configuration now. It is shown only once; if it is lost, revoke
        the registration and register the Manager again.
      </p>
      <TextField label="Secret" value={registered.secret} readOnly onFocus={(e) => e.target.select()} />
      <p aria-live={copy.error ? 'assertive' : 'polite'} className="hint">
        {copy.error?.message ?? (copied ? 'Copied.' : '')}
      </p>
      <div className="dialog-actions">
        <PendingButton
          type="button"
          data-initial-focus
          pending={copy.pending}
          pendingLabel="Copying…"
          onClick={() => void copySecret()}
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

function AttemptsDialog({ manager, onClose }: { manager: StaffManager; onClose: () => void }) {
  const list = usePagedList<ManagerAttempt>(`/staff-managers/${manager.id}/attempts`, `jobs of ${manager.displayName}`);
  return (
    <Dialog title={`Jobs of ${manager.displayName}`} open onClose={onClose}>
      <DataTable
        caption={`Jobs claimed by ${manager.displayName}`}
        list={list}
        rowKey={(a) => a.id}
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
        <button type="button" data-initial-focus onClick={onClose}>
          Close
        </button>
      </div>
    </Dialog>
  );
}
