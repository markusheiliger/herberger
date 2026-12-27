import { useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import {
  ApiError,
  api,
  isAccessDenial,
  isMutationAccessDenial,
  UnconfirmedMutation,
  withReadDeadline,
  type ManagementRead,
} from '../api/client';
import type { Member } from '../api/types';
import { AccessDeniedNotice } from '../components/AccessDeniedNotice';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog } from '../components/Dialog';
import { useNoticeActions } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { CreationButtons } from '../components/CreationButtons';
import { useCreation } from '../components/useCreation';
import { usePagedList } from '../components/usePagedList';
import { formatDateTime, memberStatusLabel } from '../format';

const memberKey = (member: Member) => member.id;

type MemberChange = 'administrator' | 'revoke' | 'reinvite';

const removeAdministratorLabel = 'Remove administrator access';

interface UncheckedChange {
  member: Member;
  operation: MemberChange;
  denial?: { error: ApiError; during: 'submission' | 'check' };
}

async function readMember(id: string, read: ManagementRead) {
  return (await read<Member>(`/members/${id}`)).data;
}

function checkMember(member: Member) {
  return withReadDeadline(
    async (read) => {
      const latest = await readMember(member.id, read);
      if (latest.version < member.version) throw new Error('The member check returned an older version.');
      return latest;
    },
    new AbortController(),
    new Error('Checking the member timed out.'),
  );
}

function reflectsChange(latest: Member, { member, operation }: UncheckedChange) {
  if (latest.version <= member.version) return false;
  switch (operation) {
    case 'administrator':
      return latest.status !== 'revoked' && latest.isAdministrator !== member.isAdministrator;
    case 'revoke':
      return latest.status === 'revoked';
    case 'reinvite':
      // A revoked member can only become invited (and then active) through reinvitation, which queues the email.
      return latest.status === 'invited' || latest.status === 'active';
  }
}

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
  const { notify, begin } = useNoticeActions();
  const running = useRef(new Set<string>());
  const [pending, setPending] = useState(new Map<string, MemberChange | 'check'>());
  const [unchecked, setUnchecked] = useState(new Map<string, UncheckedChange>());
  const [confirmation, setConfirmation] = useState<{
    member: Member;
    operation: 'administrator' | 'revoke';
  } | null>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);
  const rowActions = useRef(new Map<string, HTMLElement>());
  const focusReturn = useRef<{ id: string; control: Element } | null>(null);

  if (list.accessDenied && confirmation !== null) setConfirmation(null);

  const preserveFocus = (id: string) => {
    const control = document.activeElement;
    if (control !== null && rowActions.current.get(id)?.contains(control)) {
      focusReturn.current = { id, control };
    }
  };

  useLayoutEffect(() => {
    const previous = focusReturn.current;
    focusReturn.current = null;
    if (previous !== null && !previous.control.isConnected && document.activeElement === document.body) {
      const next = rowActions.current.get(previous.id)?.querySelector<HTMLButtonElement>('button:not(:disabled)');
      (next ?? listHeading.current)?.focus();
    }
  });

  const run = async (id: string, operation: MemberChange | 'check', work: () => Promise<void>) => {
    if (running.current.has(id)) return;
    running.current.add(id);
    setPending((current) => new Map(current).set(id, operation));
    try {
      await work();
    } finally {
      running.current.delete(id);
      setPending((current) => {
        const next = new Map(current);
        next.delete(id);
        return next;
      });
    }
  };

  const reconcile = async (change: UncheckedChange) => {
    if (list.isDenied()) return false;
    const { member, operation } = change;
    let latest: Member;
    try {
      latest = await checkMember(member);
    } catch (error) {
      if (list.isDenied()) return false;
      preserveFocus(member.id);
      if (isAccessDenial(error)) {
        setUnchecked((current) => new Map(current).set(member.id, { ...change, denial: { error, during: 'check' } }));
        return false;
      }
      setUnchecked((current) => new Map(current).set(member.id, change));
      notify(
        'error',
        `The change for ${member.displayName} could not be confirmed. Use Check current member to try again.`,
      );
      return false;
    }
    if (list.isDenied()) return false;
    preserveFocus(member.id);
    list.replace(latest, memberKey);
    setUnchecked((current) => {
      const next = new Map(current);
      next.delete(member.id);
      return next;
    });
    if (reflectsChange(latest, change)) {
      notify('success', successMessage(member, operation));
    } else {
      notify(
        'error',
        `The current record for ${member.displayName} does not confirm the change. Review the updated row before trying again.`,
      );
    }
    return true;
  };

  const change = (member: Member, operation: MemberChange) => {
    if (list.isDenied() || unchecked.has(member.id)) return;
    return run(member.id, operation, async () => {
      begin();
      try {
        const path = `/members/${member.id}`;
        const access = operation === 'administrator';
        const { data } = await api<Member>(access ? path : `${path}/${operation}`, {
          method: access ? 'PATCH' : 'POST',
          body: access ? { isAdministrator: !member.isAdministrator } : undefined,
          ifMatch: member.version,
        });
        if (list.isDenied()) return;
        preserveFocus(member.id);
        list.replace(data, memberKey);
        notify('success', successMessage(member, operation));
      } catch (error) {
        if (list.isDenied()) return;
        if (error instanceof UnconfirmedMutation) {
          await reconcile({ member, operation });
        } else if (isMutationAccessDenial(error)) {
          preserveFocus(member.id);
          setUnchecked((current) =>
            new Map(current).set(member.id, { member, operation, denial: { error, during: 'submission' } }),
          );
        } else {
          notify('error', error instanceof ApiError ? error.message : 'The member change failed. Try again.');
        }
      }
    });
  };

  const removingAdministrator = confirmation?.operation === 'administrator';
  const confirmationLabel = removingAdministrator ? removeAdministratorLabel : 'Revoke access';
  const memberName = confirmation?.member.displayName;

  return (
    <>
      <PageTitle title="Members" />
      <InviteForm onInvited={list.prepend} isDenied={list.isDenied} blocked={list.accessDenied === true} />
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
              const unresolved = unchecked.get(m.id);
              if (unresolved?.denial !== undefined) {
                return (
                  <AccessDeniedNotice
                    error={unresolved.denial.error}
                    resource="the current member record"
                    context={
                      unresolved.denial.during === 'submission'
                        ? 'The member change was denied.'
                        : `The change for ${m.displayName} could not be confirmed.`
                    }
                  />
                );
              }
              if (unresolved !== undefined) {
                return (
                  <div
                    className="row-actions"
                    ref={(element) => {
                      if (element) rowActions.current.set(m.id, element);
                      else rowActions.current.delete(m.id);
                    }}
                  >
                    <span>Change not confirmed.</span>
                    <PendingButton
                      type="button"
                      pending={operation === 'check'}
                      pendingLabel="Checking member…"
                      pendingAnnouncement={`Checking current member: ${m.displayName}.`}
                      nameSuffix={`: ${m.displayName}`}
                      onClick={(event) => {
                        const button = event.currentTarget;
                        void run(m.id, 'check', async () => {
                          begin();
                          if ((await reconcile(unresolved)) && document.activeElement === button) {
                            listHeading.current?.focus();
                          }
                        });
                      }}
                    >
                      Check current member
                    </PendingButton>
                  </div>
                );
              }
              const busy = operation !== undefined;
              if (m.status === 'revoked') {
                return (
                  <div
                    className="row-actions"
                    ref={(element) => {
                      if (element) rowActions.current.set(m.id, element);
                      else rowActions.current.delete(m.id);
                    }}
                  >
                    <PendingButton
                      type="button"
                      pending={operation === 'reinvite'}
                      aria-disabled={busy}
                      pendingLabel="Queueing…"
                      pendingAnnouncement={`Queueing a new invitation for ${m.displayName}.`}
                      nameSuffix={` ${m.displayName}`}
                      onClick={() => void change(m, 'reinvite')}
                    >
                      Invite again
                    </PendingButton>
                  </div>
                );
              }
              const accessLabel = m.isAdministrator ? removeAdministratorLabel : 'Grant administrator access';
              return (
                <div
                  className="row-actions"
                  ref={(element) => {
                    if (element) rowActions.current.set(m.id, element);
                    else rowActions.current.delete(m.id);
                  }}
                >
                  <PendingButton
                    type="button"
                    pending={operation === 'administrator'}
                    aria-disabled={busy}
                    pendingLabel="Saving…"
                    pendingAnnouncement={`Saving administrator access for ${m.displayName}.`}
                    nameSuffix={` for ${m.displayName}`}
                    onClick={() => {
                      if (m.isAdministrator) setConfirmation({ member: m, operation: 'administrator' });
                      else void change(m, 'administrator');
                    }}
                  >
                    {accessLabel}
                  </PendingButton>
                  <button
                    type="button"
                    className="danger"
                    disabled={busy}
                    aria-label={`Revoke access for ${m.displayName}`}
                    onClick={() => setConfirmation({ member: m, operation: 'revoke' })}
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
        open={confirmation !== null}
        focusFallback={listHeading}
        title={confirmationLabel}
        message={
          removingAdministrator
            ? `${memberName} will lose club-administration access but retain member access and existing team assignments.`
            : `Revoke access for ${memberName}? They are signed out at once and can’t sign in until they are invited again.`
        }
        confirmLabel={confirmationLabel}
        pendingLabel={removingAdministrator ? 'Saving…' : 'Revoking…'}
        onConfirm={async () => {
          if (confirmation !== null) await change(confirmation.member, confirmation.operation);
        }}
        onCancel={() => setConfirmation(null)}
      />
    </>
  );
}

const emptyInvitation = { email: '', displayName: '', isAdministrator: false };

function InviteForm({
  onInvited,
  isDenied,
  blocked,
}: {
  onInvited: (member: Member) => void;
  isDenied: () => boolean;
  blocked: boolean;
}) {
  const [draft, setDraft] = useState(emptyInvitation);
  const invited = (member: Member, submitted: typeof draft) => {
    onInvited(member);
    setDraft((current) => (current === submitted ? emptyInvitation : current));
    return `Invitation email queued for ${member.email}.`;
  };
  const action = useCreation({
    path: '/members/invitations',
    draft,
    lookup: readMember,
    onCreated: invited,
    onRecovered: invited,
    isDenied,
    conflictField: 'email',
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    action.submit();
  };

  return (
    <section aria-labelledby="invite-heading">
      <h2 id="invite-heading">Invite a member</h2>
      <form onSubmit={submit} noValidate>
        <TextField
          label="Email address"
          type="email"
          value={draft.email}
          onChange={(e) => {
            action.editField('email', e.target.value);
            setDraft({ ...draft, email: e.target.value });
          }}
          error={action.fieldErrors.get('email')}
          required
        />
        <TextField
          label="Name"
          value={draft.displayName}
          maxLength={120}
          onChange={(e) => {
            action.editField('displayName', e.target.value);
            setDraft({ ...draft, displayName: e.target.value });
          }}
          error={action.fieldErrors.get('displayName')}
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
        <CreationButtons
          action={action}
          blocked={blocked}
          submitLabel="Send invitation"
          pendingLabel="Queueing…"
          checkLabel="Check invitation"
          checkingLabel="Checking invitation…"
          retryLabel="Retry invitation"
        />
      </form>
    </section>
  );
}
