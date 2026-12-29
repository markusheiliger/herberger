import { useRef, useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { Member } from '../api/types';
import { DataTable } from '../components/DataTable';
import { CreationRecovery } from '../components/CreationRecovery';
import { ConfirmDialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatDateTime, memberStatusLabel } from '../format';
import { reconcileMutation } from '../operations/reconcileMutation';
import { useCreation } from '../operations/useCreation';

export function Members() {
  const list = usePagedList<Member>('/members', 'members');
  const rowAction = useAction();
  const [busyIds, setBusyIds] = useState<ReadonlyMap<string, 'row' | 'dialog'>>(new Map());
  const [revoking, setRevoking] = useState<Member | null>(null);
  const [demoting, setDemoting] = useState<Member | null>(null);

  const change = async (
    member: Member,
    path: string,
    body: { isAdministrator: boolean } | undefined,
    confirms: (current: Member) => boolean,
    message: string,
    control: 'row' | 'dialog' = 'row',
  ) => {
    setBusyIds((ids) => new Map(ids).set(member.id, control));
    await rowAction.run(async () => {
      const data = await reconcileMutation(
        async () =>
          (
            await api<Member>(path, {
              method: body === undefined ? 'POST' : 'PATCH',
              body,
              ifMatch: member.version,
            })
          ).data,
        `/members/${member.id}`,
        (current) => current.id === member.id && current.version > member.version && confirms(current),
      );
      list.replace(data, (m) => m.id);
      list.reload();
      return message;
    }, `Change access for ${member.displayName}`);
    setBusyIds((ids) => {
      const next = new Map(ids);
      next.delete(member.id);
      return next;
    });
  };

  const revoke = async () => {
    if (revoking !== null) {
      await change(
        revoking,
        `/members/${revoking.id}/revoke`,
        undefined,
        (current) => current.status === 'revoked',
        `${revoking.displayName}’s access is revoked.`,
        'dialog',
      );
      setRevoking(null);
    }
  };

  return (
    <>
      <PageTitle title="Members" />
      <InviteForm
        onInvited={(member) => {
          list.prepend(member);
          list.reload();
        }}
      />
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
              const busy = busyIds.get(m.id);
              if (m.status === 'revoked') {
                return (
                  <PendingButton
                    type="button"
                    pending={busy === 'row'}
                    disabled={busy !== undefined}
                    pendingLabel="Sending…"
                    aria-label={`Invite again ${m.displayName}`}
                    onClick={() =>
                      void change(
                        m,
                        `/members/${m.id}/reinvite`,
                        undefined,
                        (current) => current.status === 'invited' || current.status === 'active',
                        `A new invitation to ${m.displayName} is on its way.`,
                      )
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
                    pending={busy === 'row'}
                    disabled={busy !== undefined}
                    pendingLabel="Saving…"
                    aria-label={`${accessLabel} for ${m.displayName}`}
                    onClick={() =>
                      m.isAdministrator
                        ? setDemoting(m)
                        : void change(
                            m,
                            `/members/${m.id}`,
                            { isAdministrator: true },
                            (current) => current.isAdministrator,
                            `${m.displayName} now has administrator access.`,
                          )
                    }
                  >
                    {accessLabel}
                  </PendingButton>
                  <button
                    type="button"
                    className="danger"
                    disabled={busy !== undefined}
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
        title="Revoke access"
        message={`Revoke access for ${revoking?.displayName ?? ''}? They are signed out at once and can’t sign in until they are invited again.`}
        confirmLabel="Revoke access"
        pending={revoking !== null && busyIds.has(revoking.id)}
        pendingLabel="Revoking…"
        onConfirm={() => void revoke()}
        onCancel={() => setRevoking(null)}
      />
      <ConfirmDialog
        open={demoting !== null}
        title="Remove administrator access"
        message={`Remove administrator access for ${demoting?.displayName ?? ''}? They can still coach assigned teams.`}
        confirmLabel="Remove administrator access"
        pending={demoting !== null && busyIds.has(demoting.id)}
        pendingLabel="Removing access…"
        onConfirm={() => {
          if (demoting !== null) {
            void change(
              demoting,
              `/members/${demoting.id}`,
              { isAdministrator: false },
              (current) => !current.isAdministrator,
              `${demoting.displayName} no longer has administrator access.`,
              'dialog',
            ).then(() => setDemoting(null));
          }
        }}
        onCancel={() => setDemoting(null)}
      />
    </>
  );
}

function InviteForm({ onInvited }: { onInvited: (member: Member) => void }) {
  const action = useCreation<{ email: string; displayName: string; isAdministrator: boolean }, Member>(
    '/members/invitations',
    (id) => `/members/${id}`,
    (member) => {
      onInvited(member);
      return `Invitation sent to ${member.email}.`;
    },
    ({ email }) => `Invite ${email || 'member'}`,
  );
  const draft = useRef(0);
  const [email, setEmail] = useState('');
  const [displayName, setDisplayName] = useState('');
  const [isAdministrator, setIsAdministrator] = useState(false);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (action.pending || action.unconfirmed) {
      return;
    }
    const submittedDraft = draft.current;
    const invited = await action.create({ email, displayName, isAdministrator });
    if (invited && submittedDraft === draft.current) {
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
          onChange={(e) => {
            draft.current++;
            setEmail(e.target.value);
          }}
          error={action.submittedValues?.email === email ? action.error?.fieldError('email') : undefined}
          required
        />
        <TextField
          label="Name"
          value={displayName}
          maxLength={120}
          onChange={(e) => {
            draft.current++;
            setDisplayName(e.target.value);
          }}
          error={
            action.submittedValues?.displayName === displayName ? action.error?.fieldError('displayName') : undefined
          }
          required
        />
        <div className="checkbox">
          <input
            id="invite-administrator"
            type="checkbox"
            checked={isAdministrator}
            onChange={(e) => {
              draft.current++;
              setIsAdministrator(e.target.checked);
            }}
          />
          <label htmlFor="invite-administrator">Administrator access</label>
        </div>
        <PendingButton type="submit" pending={action.pending} disabled={action.unconfirmed} pendingLabel="Sending…">
          Send invitation
        </PendingButton>
      </form>
      <CreationRecovery {...action} />
    </section>
  );
}
