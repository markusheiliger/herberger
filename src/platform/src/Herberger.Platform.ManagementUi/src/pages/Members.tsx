import { useState, type FormEvent } from 'react';
import { api, ApiError } from '../api/client';
import type { Member } from '../api/types';
import { DataTable } from '../components/DataTable';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { ReviewChangeDialog } from '../components/ReviewChangeDialog';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';
import { formatDateTime, memberStatusLabel } from '../format';

type Change = 'grant' | 'remove' | 'revoke' | 'reinvite';

const labels: Record<Change, string> = {
  grant: 'Grant administrator access',
  remove: 'Remove administrator access',
  revoke: 'Revoke access',
  reinvite: 'Invite again',
};

function unavailable(member: Member, change: Change) {
  if (change === 'reinvite') {
    return member.status === 'revoked' ? undefined : 'This member no longer needs a new invitation.';
  }
  if (member.status === 'revoked') {
    return 'This member’s access is already revoked.';
  }
  if (change !== 'revoke' && member.isAdministrator === (change === 'grant')) {
    return 'The member already has the requested administrator access setting.';
  }
}

export function Members() {
  const list = usePagedList<Member>('/members');
  const rowAction = useAction();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [reviewing, setReviewing] = useState<{ member: Member; change: Change; staleMessage?: string } | null>(null);

  const save = async (member: Member, change: Change) => {
    const path = `/members/${member.id}`;
    const { data } =
      change === 'revoke' || change === 'reinvite'
        ? await api<Member>(`${path}/${change}`, { method: 'POST', ifMatch: member.version })
        : await api<Member>(path, {
            method: 'PATCH',
            body: { isAdministrator: change === 'grant' },
            ifMatch: member.version,
          });
    list.replace(data, (m) => m.id);
    switch (change) {
      case 'grant':
        return `${data.displayName} now has administrator access.`;
      case 'remove':
        return `${data.displayName} no longer has administrator access.`;
      case 'revoke':
        return `${data.displayName}’s access is revoked.`;
      case 'reinvite':
        return `A new invitation to ${data.displayName} is queued for delivery.`;
    }
  };

  const change = async (member: Member, intent: Change) => {
    if (busyId !== null || reviewing !== null) {
      return;
    }
    setBusyId(member.id);
    await rowAction.run(async () => {
      try {
        return await save(member, intent);
      } catch (error) {
        if (error instanceof ApiError && error.problem.staleVersion === true) {
          setReviewing({ member, change: intent, staleMessage: error.message });
          return undefined;
        }
        throw error;
      }
    });
    setBusyId(null);
  };

  return (
    <>
      <PageTitle title="Members" />
      <InviteForm onInvited={list.prepend} />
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
              const busy = busyId === m.id && rowAction.pending;
              if (m.status === 'revoked') {
                return (
                  <PendingButton
                    type="button"
                    pending={busy}
                    disabled={busyId !== null && !busy}
                    pendingLabel="Queueing…"
                    aria-label={`Invite again ${m.displayName}`}
                    onClick={() => void change(m, 'reinvite')}
                  >
                    Invite again
                  </PendingButton>
                );
              }
              const intent = m.isAdministrator ? 'remove' : 'grant';
              const accessLabel = labels[intent];
              return (
                <div className="row-actions">
                  <PendingButton
                    type="button"
                    pending={busy}
                    disabled={busyId !== null && !busy}
                    pendingLabel="Saving…"
                    aria-label={`${accessLabel} for ${m.displayName}`}
                    onClick={() => void change(m, intent)}
                  >
                    {accessLabel}
                  </PendingButton>
                  <button
                    type="button"
                    className="danger"
                    disabled={busyId !== null}
                    aria-label={`Revoke access for ${m.displayName}`}
                    onClick={() => setReviewing({ member: m, change: 'revoke' })}
                  >
                    Revoke access
                  </button>
                </div>
              );
            },
          },
        ]}
      />
      {reviewing === null ? null : (
        <ReviewChangeDialog
          record={reviewing.member}
          title={labels[reviewing.change]}
          refreshLabel="Refresh member"
          pendingLabel={
            reviewing.change === 'revoke' ? 'Revoking…' : reviewing.change === 'reinvite' ? 'Queueing…' : 'Saving…'
          }
          staleMessage={reviewing.staleMessage}
          message={(m) =>
            reviewing.change === 'revoke'
              ? `Revoke access for ${m.displayName}? They are signed out at once and can’t sign in until they are invited again.`
              : `${labels[reviewing.change]} for ${m.displayName}?`
          }
          review={(m) =>
            `${m.displayName}: ${memberStatusLabel(m.status)}. Administrator access: ${m.isAdministrator ? 'Yes' : 'No'}.`
          }
          unavailable={(m) => unavailable(m, reviewing.change)}
          reload={async () => {
            const id = reviewing.member.id;
            const { data } = await api<Member | null>(`/members/${id}`);
            if (
              data?.id !== id ||
              !Number.isInteger(data.version) ||
              typeof data.displayName !== 'string' ||
              typeof data.isAdministrator !== 'boolean' ||
              !['active', 'invited', 'revoked'].includes(data.status)
            ) {
              throw new ApiError({
                type: 'about:blank',
                title: 'The current member could not be read.',
                status: 0,
                detail: 'The current member could not be read. Try refreshing again.',
              });
            }
            list.replace(data, (m) => m.id);
            return data;
          }}
          save={(m) => save(m, reviewing.change)}
          onClose={() => setReviewing(null)}
        />
      )}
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
      return `Invitation to ${data.email} is queued for delivery.`;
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
