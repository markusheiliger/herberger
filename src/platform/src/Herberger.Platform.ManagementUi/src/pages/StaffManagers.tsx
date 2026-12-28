import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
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
  const list = usePagedList<StaffManager>('/staff-managers');
  const [secret, setSecret] = useState<StaffManagerRegistered | null>(null);
  const [revoking, setRevoking] = useState<StaffManager | null>(null);
  const [inspecting, setInspecting] = useState<StaffManager | null>(null);
  const revoke = useAction();
  const check = useAction();

  const checkSettlement = (manager: StaffManager) =>
    check.run(async () => {
      const { data } = await api<StaffManager>(`/staff-managers/${manager.id}`);
      list.replace(data, (m) => m.id);
      return data.settlementStatus ? `${manager.displayName}: ${settlementLabels[data.settlementStatus]}.` : undefined;
    });

  const confirmRevoke = async () => {
    const manager = revoking;
    if (manager === null) {
      return;
    }
    const ok = await revoke.run(async () => {
      const { data } = await api<StaffManager>(`/staff-managers/${manager.id}/revoke`, { method: 'POST' });
      list.replace(data, (m) => m.id);
      return `${manager.displayName} is revoked. Closing its open attempts and emailing its contact were queued.`;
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
            cell: (m) => (m.settlementStatus ? settlementLabels[m.settlementStatus] : '—'),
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
                    pending={check.pending}
                    pendingLabel="Checking…"
                    onClick={() => void checkSettlement(m)}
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
  const action = useCreation<{ displayName: string; contactEmail: string }, StaffManager & { secret?: string }>(
    '/staff-managers',
    (id) => `/staff-managers/${id}`,
    ({ secret, ...registered }) => {
      onRegistered(registered);
      setDisplayName('');
      setContactEmail('');
      if (secret !== undefined) {
        onSecret({ ...registered, secret });
        return `${registered.displayName} is registered. Copy its secret now.`;
      }
      return `${registered.displayName} is registered, but its secret cannot be recovered. Revoke this registration and register a replacement.`;
    },
    'registrationId',
  );

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!action.pending && !action.unconfirmed) {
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
  const [copied, setCopied] = useState<'idle' | 'copied' | 'failed'>('idle');
  const copy = async () => {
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
        {copied === 'copied'
          ? 'Copied.'
          : copied === 'failed'
            ? "Copying didn't work. Select the secret and copy it."
            : ''}
      </p>
      <div className="dialog-actions">
        <button type="button" data-initial-focus onClick={() => void copy()}>
          Copy secret
        </button>
        <button type="button" onClick={onClose}>
          I have stored the secret
        </button>
      </div>
    </Dialog>
  );
}

function AttemptsDialog({ manager, onClose }: { manager: StaffManager; onClose: () => void }) {
  const list = usePagedList<ManagerAttempt>(`/staff-managers/${manager.id}/attempts`);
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
