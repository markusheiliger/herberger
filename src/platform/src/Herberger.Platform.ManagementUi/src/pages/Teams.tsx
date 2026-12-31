import { useId, useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { Member, Team } from '../api/types';
import { CreationStatus } from '../components/CreationStatus';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { ErrorNotice } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useCreation } from '../operations/useCreation';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';

const maxCoaches = 500;
const maxRosterBytes = 32 * 1024;

export function Teams() {
  const list = usePagedList<Team>('/teams');
  const [renaming, setRenaming] = useState<Team | null>(null);
  const [coaching, setCoaching] = useState<Team | null>(null);
  const [archiving, setArchiving] = useState<Team | null>(null);
  const archive = useAction();

  const confirmArchive = async () => {
    const team = archiving;
    if (team === null) {
      return;
    }
    await archive.run(async () => {
      await api(`/teams/${team.id}/archive`, { method: 'POST', ifMatch: team.version });
      list.reload();
      return `${team.name} is archived.`;
    });
    setArchiving(null);
  };

  return (
    <>
      <PageTitle title="Teams" />
      <CreateTeamForm onCreated={list.reload} />
      <h2>All teams</h2>
      <DataTable
        caption="Teams of the club"
        list={list}
        rowKey={(t) => t.id}
        empty="There are no teams yet. Create one with the form above."
        columns={[
          { header: 'Name', cell: (t) => t.name },
          { header: 'Status', cell: (t) => (t.archived ? 'Archived' : 'Active') },
          {
            header: 'Coaches',
            cell: (t) => (t.coachIds.length === 0 ? 'No coaches yet' : `${t.coachIds.length} assigned`),
          },
          {
            header: 'Actions',
            cell: (t) =>
              t.archived ? (
                '—'
              ) : (
                <div className="row-actions">
                  <button type="button" aria-label={`Rename ${t.name}`} onClick={() => setRenaming(t)}>
                    Rename
                  </button>
                  <button type="button" aria-label={`Edit coaches of ${t.name}`} onClick={() => setCoaching(t)}>
                    Edit coaches
                  </button>
                  <button
                    type="button"
                    className="danger"
                    aria-label={`Archive team ${t.name}`}
                    onClick={() => setArchiving(t)}
                  >
                    Archive team
                  </button>
                </div>
              ),
          },
        ]}
      />
      {renaming === null ? null : (
        <RenameDialog
          team={renaming}
          onDone={(team) => {
            if (team !== undefined) {
              list.reload();
            }
            setRenaming(null);
          }}
        />
      )}
      {coaching === null ? null : (
        <CoachesDialog
          team={coaching}
          onDone={(team) => {
            if (team !== undefined) {
              list.reload();
            }
            setCoaching(null);
          }}
        />
      )}
      <ConfirmDialog
        open={archiving !== null}
        title="Archive team"
        message={`Archive ${archiving?.name ?? ''}? Its coaches no longer see the team or its matches and videos. Nothing is deleted.`}
        confirmLabel="Archive team"
        pending={archive.pending}
        pendingLabel="Archiving…"
        onConfirm={() => void confirmArchive()}
        onCancel={() => setArchiving(null)}
      />
    </>
  );
}

const emptyTeam = { name: '' };

function CreateTeamForm({ onCreated }: { onCreated: () => void }) {
  const [draft, setDraft] = useState(emptyTeam);
  const action = useCreation<Team, typeof emptyTeam>('/teams', '/teams', (team, submitted) => {
    onCreated();
    setDraft((current) => (current === submitted ? emptyTeam : current));
    return `${team.name} is created.`;
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.recovery === undefined) {
      void action.create(draft);
    }
  };

  return (
    <section aria-labelledby="create-team-heading">
      <h2 id="create-team-heading">Create a team</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Team name"
          value={draft.name}
          maxLength={120}
          onChange={(e) => setDraft({ name: e.target.value })}
          error={action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined)}
          required
        />
        <PendingButton
          type="submit"
          disabled={action.recovery !== undefined}
          pending={action.pending}
          pendingLabel="Creating…"
        >
          Create team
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

function RenameDialog({ team, onDone }: { team: Team; onDone: (team?: Team) => void }) {
  const action = useAction({ reportError: false });
  const [name, setName] = useState(team.name);
  const nameError =
    action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    let renamed: Team | undefined;
    const ok = await action.run(async () => {
      renamed = (await api<Team>(`/teams/${team.id}`, { method: 'PATCH', body: { name }, ifMatch: team.version })).data;
      return `The team is now called ${renamed.name}.`;
    });
    if (ok) {
      onDone(renamed);
    }
  };

  return (
    <Dialog title={`Rename ${team.name}`} open onClose={() => onDone()}>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="New team name"
          value={name}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={nameError}
          announceError
          required
        />
        <ErrorNotice message={nameError === undefined ? (action.error?.message ?? '') : ''} />
        <div className="dialog-actions">
          <button type="button" onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton type="submit" pending={action.pending} pendingLabel="Saving…">
            Save name
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}

function CoachesDialog({ team, onDone }: { team: Team; onDone: (team?: Team) => void }) {
  const action = useAction({ reportError: false });
  const members = usePagedList<Member>('/members?eligibleForCoaching=true');
  const [selected, setSelected] = useState(new Set(team.coachIds));
  const body = { memberIds: [...selected] };
  const tooLarge = selected.size > maxCoaches || new TextEncoder().encode(JSON.stringify(body)).length > maxRosterBytes;
  const rosterError = action.error?.fieldError('memberIds');
  const rosterErrorId = useId();

  const toggle = (id: string, checked: boolean) =>
    setSelected((current) => {
      const next = new Set(current);
      if (checked) {
        next.add(id);
      } else {
        next.delete(id);
      }
      return next;
    });

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (tooLarge) {
      return;
    }
    let updated: Team | undefined;
    const ok = await action.run(async () => {
      updated = (
        await api<Team>(`/teams/${team.id}/coaches`, {
          method: 'PUT',
          body,
          ifMatch: team.version,
        })
      ).data;
      return `The coaches of ${team.name} are saved.`;
    });
    if (ok) {
      onDone(updated);
    }
  };

  return (
    <Dialog title={`Coaches of ${team.name}`} open onClose={() => onDone()}>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <fieldset aria-describedby={rosterError === undefined ? undefined : rosterErrorId}>
          <legend>Choose the members who coach this team. Administrators can coach too.</legend>
          <p>
            {selected.size} selected. Select at most {maxCoaches} coaches (32 KiB per roster).
          </p>
          <DataTable
            caption="Eligible members"
            list={members}
            rowKey={(member) => member.id}
            empty="There are no members to choose from. Invite members on the Members page first."
            columns={[
              {
                header: 'Member',
                cell: (member) => (
                  <div className="checkbox">
                    <input
                      id={`coach-${member.id}`}
                      type="checkbox"
                      checked={selected.has(member.id)}
                      onChange={(e) => toggle(member.id, e.target.checked)}
                    />
                    <label htmlFor={`coach-${member.id}`}>
                      {member.displayName}
                      {member.isAdministrator ? ' (administrator)' : ''}
                      {member.status === 'invited' ? ' (invited)' : ''}
                    </label>
                  </div>
                ),
              },
            ]}
          />
        </fieldset>
        {tooLarge ? (
          <p aria-live="assertive" className="field-error">
            Select fewer coaches to save this roster.
          </p>
        ) : null}
        <ErrorNotice id={rosterErrorId} message={rosterError ?? action.error?.message ?? ''} />
        <div className="dialog-actions">
          <button type="button" onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton type="submit" disabled={tooLarge} pending={action.pending} pendingLabel="Saving…">
            Save coaches
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}
