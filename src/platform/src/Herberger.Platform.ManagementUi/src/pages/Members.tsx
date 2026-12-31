import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { Member } from '../api/types';
import { CreationStatus } from '../components/CreationStatus';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatDateTime, memberStatusLabel } from '../format';
import { useCreation } from '../operations/useCreation';

type MemberAction = 'access' | 'reinvite' | 'revoke';

export function Members() {
  const list = usePagedList<Member>('/members', { keepRowsOnReload: true });
  const rowAction = useAction();
  const [busy, setBusy] = useState<{ memberId: string; action: MemberAction } | null>(null);
  const [revoking, setRevoking] = useState<Member | null>(null);
  const [demoting, setDemoting] = useState<Member | null>(null);
  const rowsBusy = rowAction.pending || list.loading;

  const change = async (member: Member, action: MemberAction, body: unknown, message: string) => {
    setBusy({ memberId: member.id, action });
    const path = `/members/${member.id}${action === 'access' ? '' : `/${action}`}`;
    await rowAction.run(async () => {
      await api<Member>(path, {
        method: body === undefined ? 'POST' : 'PATCH',
        body,
        ifMatch: member.version,
      });
      list.reload();
      return message;
    });
    setBusy(null);
  };

  const demote = async () => {
    if (demoting !== null) {
      await change(
        demoting,
        'access',
        { isAdministrator: false },
        `${demoting.displayName} no longer has administrator access.`,
      );
      setDemoting(null);
    }
  };

  const revoke = async () => {
    if (revoking !== null) {
      await change(revoking, 'revoke', undefined, `${revoking.displayName}’s access is revoked.`);
      setRevoking(null);
    }
  };

  return (
    <>
      <PageTitle title="Members" />
      <InviteForm onInvited={list.reload} />
      <h2>All members</h2>
      <DataTable
        caption="Members of the club"
        list={list}
        rowKey={(m) => m.id}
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
              const memberAction = busy?.memberId === m.id && rowAction.pending ? busy.action : null;
              if (m.status === 'revoked') {
                return (
                  <PendingButton
                    type="button"
                    pending={rowsBusy}
                    pendingLabel={memberAction === 'reinvite' ? 'Sending…' : 'Please wait…'}
                    aria-label={`Invite again ${m.displayName}`}
                    onClick={() =>
                      void change(m, 'reinvite', undefined, `A new invitation to ${m.displayName} is on its way.`)
                    }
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
                    pending={rowsBusy}
                    pendingLabel={memberAction === 'access' ? 'Saving…' : 'Please wait…'}
                    aria-label={`${accessLabel} for ${m.displayName}`}
                    onClick={() => {
                      if (m.isAdministrator) {
                        setDemoting(m);
                      } else {
                        void change(
                          m,
                          'access',
                          { isAdministrator: true },
                          `${m.displayName} now has administrator access.`,
                        );
                      }
                    }}
                  >
                    {accessLabel}
                  </PendingButton>
                  <PendingButton
                    type="button"
                    className="danger"
                    pending={rowsBusy}
                    pendingLabel={memberAction === 'revoke' ? 'Revoking…' : 'Please wait…'}
                    aria-label={`Revoke access for ${m.displayName}`}
                    onClick={() => setRevoking(m)}
                  >
                    Revoke access
                  </PendingButton>
                </div>
              );
            },
          },
        ]}
      />
      <ConfirmDialog
        open={revoking !== null}
        title="Revoke access"
        message={`Revoke access for ${revoking?.displayName ?? ''}? They are signed out at once and can’t sign in until they are invited again.`}
        confirmLabel="Revoke access"
        pending={rowAction.pending}
        pendingLabel="Revoking…"
        onConfirm={() => void revoke()}
        onCancel={() => setRevoking(null)}
      />
      <ConfirmDialog
        open={demoting !== null}
        title="Remove administrator access"
        message={`Remove administrator access for ${demoting?.displayName ?? ''}? They keep their coaching access.`}
        confirmLabel="Remove administrator access"
        pending={rowAction.pending}
        pendingLabel="Removing administrator access…"
        onConfirm={() => void demote()}
        onCancel={() => setDemoting(null)}
      />
    </>
  );
}

const emptyInvitation = { email: '', displayName: '', isAdministrator: false };

function InviteForm({ onInvited }: { onInvited: () => void }) {
  const [draft, setDraft] = useState(emptyInvitation);
  const action = useCreation<Member, typeof emptyInvitation>(
    '/members/invitations',
    '/members',
    (member, submitted) => {
      onInvited();
      setDraft((current) => (current === submitted ? emptyInvitation : current));
      return `Invitation sent to ${member.email}.`;
    },
  );

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.recovery === undefined) {
      void action.create(draft);
    }
  };

  return (
    <section aria-labelledby="invite-heading">
      <h2 id="invite-heading">Invite a member</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Email address"
          type="email"
          value={draft.email}
          onChange={(e) => setDraft({ ...draft, email: e.target.value })}
          error={action.error?.fieldError('email')}
          required
        />
        <TextField
          label="Name"
          value={draft.displayName}
          maxLength={120}
          onChange={(e) => setDraft({ ...draft, displayName: e.target.value })}
          error={action.error?.fieldError('displayName')}
          required
        />
        <div className="checkbox">
          <input
            id="invite-administrator"
            type="checkbox"
            checked={draft.isAdministrator}
            onChange={(e) => setDraft({ ...draft, isAdministrator: e.target.checked })}
          />
          <label htmlFor="invite-administrator">Administrator access</label>
        </div>
        <PendingButton
          type="submit"
          disabled={action.recovery !== undefined}
          pending={action.pending}
          pendingLabel="Sending…"
        >
          Send invitation
        </PendingButton>
      </form>
      <CreationStatus
        checked={action.checked}
        recovery={action.recovery}
        pending={action.pending}
        onCheck={() => void action.check()}
        onRetry={() => void action.retry()}
      />
    </section>
  );
}
