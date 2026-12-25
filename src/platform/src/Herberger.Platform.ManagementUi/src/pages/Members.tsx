import { useRef, useState, type FormEvent } from 'react';
import { ApiError, api } from '../api/client';
import type { Member } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { useNotify } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatDateTime, memberStatusLabel } from '../format';

const memberKey = (member: Member) => member.id;

type MemberChange = 'administrator' | 'revoke' | 'reinvite';

function successMessage(member: Member, change: MemberChange) {
  switch (change) {
    case 'administrator':
      return member.isAdministrator
        ? `${member.displayName} no longer has administrator access.`
        : `${member.displayName} now has administrator access.`;
    case 'revoke':
      return `${member.displayName}’s access is revoked.`;
    case 'reinvite':
      return `A new invitation email for ${member.displayName} is queued.`;
  }
}

export function Members() {
  const list = usePagedList('/members', { key: memberKey });
  const notify = useNotify();
  const running = useRef(new Set<string>());
  const [pending, setPending] = useState(new Map<string, MemberChange>());
  const [revoking, setRevoking] = useState<Member | null>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);

  const change = async (member: Member, operation: MemberChange) => {
    if (running.current.has(member.id)) return;
    running.current.add(member.id);
    setPending((current) => new Map(current).set(member.id, operation));
    try {
      const path = `/members/${member.id}`;
      const access = operation === 'administrator';
      const { data } = await api<Member>(access ? path : `${path}/${operation}`, {
        method: access ? 'PATCH' : 'POST',
        body: access ? { isAdministrator: !member.isAdministrator } : undefined,
        ifMatch: member.version,
      });
      list.replace(data, memberKey);
      notify('success', successMessage(member, operation));
    } catch (error) {
      notify('error', error instanceof ApiError ? error.message : 'The member change failed. Try again.');
    } finally {
      running.current.delete(member.id);
      setPending((current) => {
        const next = new Map(current);
        next.delete(member.id);
        return next;
      });
    }
  };

  const revoke = async () => {
    if (revoking !== null) {
      await change(revoking, 'revoke');
    }
  };

  return (
    <>
      <PageTitle title="Members" />
      <InviteForm onInvited={list.prepend} />
      <h2 ref={listHeading} tabIndex={-1}>
        All members
      </h2>
      <DataTable
        caption="Members of the club"
        list={list}
        rowKey={memberKey}
        empty="There are no members yet. Invite someone with the form above."
        columns={[
          { header: 'Name', cell: (m) => m.displayName },
          { header: 'Email address', cell: (m) => m.email },
          { header: 'Status', cell: (m) => memberStatusLabel(m.status) },
          { header: 'Administrator access', cell: (m) => (m.isAdministrator ? 'Yes' : 'No') },
          { header: 'Invited', cell: (m) => formatDateTime(m.invitedAt) },
          {
            header: 'Actions',
            cell: (m) => {
              const operation = pending.get(m.id);
              const busy = operation !== undefined;
              if (m.status === 'revoked') {
                return (
                  <PendingButton
                    type="button"
                    pending={operation === 'reinvite'}
                    aria-disabled={busy}
                    pendingLabel="Queueing…"
                    aria-label={`Invite again ${m.displayName}`}
                    onClick={() => void change(m, 'reinvite')}
                  >
                    Invite again
                  </PendingButton>
                );
              }
              const accessLabel = m.isAdministrator ? 'Remove administrator access' : 'Grant administrator access';
              return (
                <div className="row-actions">
                  <PendingButton
                    type="button"
                    pending={operation === 'administrator'}
                    aria-disabled={busy}
                    pendingLabel="Saving…"
                    aria-label={`${accessLabel} for ${m.displayName}`}
                    onClick={() => void change(m, 'administrator')}
                  >
                    {accessLabel}
                  </PendingButton>
                  <button
                    type="button"
                    className="danger"
                    disabled={busy}
                    aria-label={`Revoke access for ${m.displayName}`}
                    onClick={() => setRevoking(m)}
                  >
                    Revoke access
                  </button>
                </div>
              );
            },
          },
        ]}
      />
      <ConfirmDialog
        open={revoking !== null}
        focusFallback={listHeading}
        title="Revoke access"
        message={`Revoke access for ${revoking?.displayName ?? ''}? They are signed out at once and can’t sign in until they are invited again.`}
        confirmLabel="Revoke access"
        pendingLabel="Revoking…"
        onConfirm={revoke}
        onCancel={() => setRevoking(null)}
      />
    </>
  );
}

function InviteForm({ onInvited }: { onInvited: (member: Member) => void }) {
  const action = useAction();
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [isAdministrator, setIsAdministrator] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const invited = await action.run(async () => {
      const { data } = await api<Member>('/members/invitations', {
        method: 'POST',
        body: { email, displayName, isAdministrator },
      });
      onInvited(data);
      return `Invitation email queued for ${data.email}.`;
    });
    if (invited) {
      setEmail('');
      setDisplayName('');
      setIsAdministrator(false);
    }
  };

  return (
    <section aria-labelledby="invite-heading">
      <h2 id="invite-heading">Invite a member</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Email address"
          type="email"
          value={email}
          onChange={(e) => setEmail(e.target.value)}
          error={action.error?.fieldError('email')}
          required
        />
        <TextField
          label="Name"
          value={displayName}
          maxLength={120}
          onChange={(e) => setDisplayName(e.target.value)}
          error={action.error?.fieldError('displayName')}
          required
        />
        <div className="checkbox">
          <input
            id="invite-administrator"
            type="checkbox"
            checked={isAdministrator}
            onChange={(e) => setIsAdministrator(e.target.checked)}
          />
          <label htmlFor="invite-administrator">Administrator access</label>
        </div>
        <PendingButton type="submit" pending={action.pending} pendingLabel="Queueing…">
          Send invitation
        </PendingButton>
      </form>
    </section>
  );
}
