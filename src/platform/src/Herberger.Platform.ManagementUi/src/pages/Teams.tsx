import { useEffect, useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '../api/client';
import type { Member, Team, TeamCoach } from '../api/types';
import { DataTable } from '../components/DataTable';
import { Dialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { ReviewChangeDialog } from '../components/ReviewChangeDialog';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList, type PagedList } from '../components/usePagedList';

export function Teams() {
  const list = usePagedList<Team>('/teams');
  const [renaming, setRenaming] = useState<Team | null>(null);
  const [coaching, setCoaching] = useState<Team | null>(null);
  const [viewing, setViewing] = useState<Team | null>(null);
  const [archiving, setArchiving] = useState<Team | null>(null);

  return (
    <>
      <PageTitle title="Teams" />
      <CreateTeamForm onCreated={list.prepend} />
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
            cell: (t) => (
              <button type="button" aria-label={`View coaches of ${t.name}`} onClick={() => setViewing(t)}>
                View coaches
              </button>
            ),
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
              list.replace(team, (t) => t.id);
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
              list.replace(team, (t) => t.id);
            }
            setCoaching(null);
          }}
        />
      )}
      {viewing === null ? null : <RosterDialog team={viewing} onClose={() => setViewing(null)} />}
      {archiving === null ? null : (
        <ReviewChangeDialog
          record={archiving}
          title="Archive team"
          refreshLabel="Refresh team"
          pendingLabel="Archiving…"
          message={(team) =>
            `Archive ${team.name}? Its coaches no longer see the team or its matches and videos. Nothing is deleted.`
          }
          review={(team) => `Current team name: ${team.name}.`}
          unavailable={(team) => (team.archived ? 'This team is already archived. Close this dialog.' : undefined)}
          reload={async () => {
            const team = await readTeam(archiving.id);
            list.replace(team, (t) => t.id);
            return team;
          }}
          save={async (team) => {
            const { data } = await api<Team>(`/teams/${team.id}/archive`, { method: 'POST', ifMatch: team.version });
            list.replace(data, (t) => t.id);
            return `${data.name} is archived.`;
          }}
          onClose={() => setArchiving(null)}
        />
      )}
    </>
  );
}

function CreateTeamForm({ onCreated }: { onCreated: (team: Team) => void }) {
  const action = useAction();
  const [name, setName] = useState('');

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const created = await action.run(async () => {
      const { data } = await api<Team>('/teams', { method: 'POST', body: { name } });
      onCreated(data);
      return `${data.name} is created.`;
    });
    if (created) {
      setName('');
    }
  };

  return (
    <section aria-labelledby="create-team-heading">
      <h2 id="create-team-heading">Create a team</h2>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Team name"
          value={name}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined)}
          required
        />
        <PendingButton type="submit" pending={action.pending} pendingLabel="Creating…">
          Create team
        </PendingButton>
      </form>
    </section>
  );
}

function RenameDialog({ team, onDone }: { team: Team; onDone: (team?: Team) => void }) {
  const edit = useTeamEdit(team);
  const { action, current, saveBlocked } = edit;
  const [name, setName] = useState(team.name);
  const fieldError = action.error?.fieldError('name');

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (saveBlocked || action.pending) {
      return;
    }
    let renamed: Team | undefined;
    const ok = await action.run(async () => {
      renamed = (await api<Team>(`/teams/${team.id}`, { method: 'PATCH', body: { name }, ifMatch: current.version }))
        .data;
      return `The team is now called ${renamed.name}.`;
    });
    if (ok) {
      onDone(renamed);
    }
  };

  return (
    <Dialog title={`Rename ${team.name}`} open onClose={() => onDone()}>
      <TeamRefresh edit={edit} review={`Current team name: ${current.name}. Review it before saving your new name.`} />
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="New team name"
          value={name}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={fieldError}
          required
        />
        <SaveError message={fieldError === undefined ? action.error?.message : undefined} />
        <div className="dialog-actions">
          <button type="button" onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton type="submit" pending={action.pending} pendingLabel="Saving…" disabled={saveBlocked}>
            Save name
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}

function RosterDialog({ team, onClose }: { team: Team; onClose: () => void }) {
  const roster = usePagedList<TeamCoach>(`/teams/${team.id}/coaches`);
  return (
    <Dialog title={`Assigned coaches of ${team.name}`} open onClose={onClose}>
      <RosterTable roster={roster} />
      <button type="button" onClick={onClose}>
        Close
      </button>
    </Dialog>
  );
}

function RosterTable({ roster }: { roster: PagedList<TeamCoach> }) {
  return (
    <DataTable
      caption="Assigned coaches"
      list={roster}
      rowKey={(coach) => coach.id}
      empty="No coaches are assigned to this team."
      columns={[
        { header: 'Name', cell: (coach) => `${coach.displayName}${coach.status === 'revoked' ? ' (revoked)' : ''}` },
      ]}
    />
  );
}

function CoachesDialog({ team, onDone }: { team: Team; onDone: (team?: Team) => void }) {
  const roster = usePagedList<TeamCoach>(`/teams/${team.id}/coaches`);
  const members = usePagedList<Member>('/members');
  const edit = useTeamEdit(team, roster.reload);
  const { action, current, saveBlocked } = edit;
  const [changes, setChanges] = useState(new Map<string, boolean>());
  const fieldError = action.error?.fieldError('memberIds');
  const rosterComplete = !roster.loading && roster.error === null && !roster.hasMore;
  const revoked = new Set(
    [...roster.items, ...members.items].filter((member) => member.status === 'revoked').map((member) => member.id),
  );
  const assigned = new Set(roster.items.filter((coach) => !revoked.has(coach.id)).map((coach) => coach.id));
  const eligible = members.items.filter((member) => !revoked.has(member.id));
  const hasRevokedAssignments = roster.items.some((coach) => revoked.has(coach.id));

  const toggle = (id: string, checked: boolean) =>
    setChanges((previous) => {
      const next = new Map(previous);
      if (checked === assigned.has(id)) {
        next.delete(id);
      } else {
        next.set(id, checked);
      }
      return next;
    });

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (!rosterComplete || saveBlocked || action.pending) {
      return;
    }

    const selected = new Set(assigned);
    for (const [id, checked] of changes) {
      if (checked && !revoked.has(id)) {
        selected.add(id);
      } else {
        selected.delete(id);
      }
    }
    let updated: Team | undefined;
    const ok = await action.run(async () => {
      updated = (
        await api<Team>(`/teams/${team.id}/coaches`, {
          method: 'PUT',
          body: { memberIds: [...selected] },
          ifMatch: current.version,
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
      <TeamRefresh edit={edit} review="Review the current assignments below before saving your coach changes." roster />
      {!rosterComplete ? <p>Load all assigned coaches before saving changes.</p> : null}
      <RosterTable roster={roster} />
      {hasRevokedAssignments ? (
        <p>Saving removes revoked members from this roster. Their access stays revoked.</p>
      ) : null}
      <form onSubmit={(event) => void submit(event)} noValidate>
        <fieldset
          disabled={!rosterComplete || saveBlocked}
          aria-describedby={fieldError === undefined ? undefined : 'coach-choice-error'}
        >
          <legend>Choose the members who coach this team. Administrators can coach too.</legend>
          {eligible.length === 0 && !members.loading && members.error === null && !members.hasMore ? (
            <p>There are no members to choose from. Invite members on the Members page first.</p>
          ) : null}
          {eligible.map((m) => (
            <div className="checkbox" key={m.id}>
              <input
                id={`coach-${m.id}`}
                type="checkbox"
                checked={changes.get(m.id) ?? assigned.has(m.id)}
                onChange={(e) => toggle(m.id, e.target.checked)}
              />
              <label htmlFor={`coach-${m.id}`}>
                {m.displayName}
                {m.isAdministrator ? ' (administrator)' : ''}
                {m.status === 'invited' ? ' (invited)' : ''}
              </label>
            </div>
          ))}
        </fieldset>
        <p aria-live="polite" className="list-status">
          {members.loading ? 'Loading members…' : ''}
        </p>
        {members.error === null ? null : (
          <div className="list-error" role="alert">
            <p>{members.error.message}</p>
            <button type="button" onClick={members.items.length === 0 ? members.reload : members.loadMore}>
              Try loading members again
            </button>
          </div>
        )}
        {members.hasMore && members.error === null ? (
          <button type="button" onClick={members.loadMore} aria-busy={members.loading} disabled={members.loading}>
            Load more members
          </button>
        ) : null}
        <p id="coach-choice-error" role="alert" className={fieldError === undefined ? undefined : 'field-error'}>
          {fieldError}
        </p>
        <SaveError message={fieldError === undefined ? action.error?.message : undefined} />
        <div className="dialog-actions">
          <button type="button" onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton
            type="submit"
            pending={action.pending}
            pendingLabel="Saving…"
            disabled={!rosterComplete || saveBlocked}
          >
            Save coaches
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}

async function readTeam(id: string) {
  const { data } = await api<Team | null | undefined>(`/teams/${id}`);
  if (
    data?.id !== id ||
    !Number.isInteger(data.version) ||
    typeof data.name !== 'string' ||
    typeof data.archived !== 'boolean'
  ) {
    throw new ApiError({
      type: 'about:blank',
      title: 'The current team could not be read.',
      status: 0,
      detail: 'The current team could not be read. Try refreshing again.',
    });
  }
  return data;
}

function useTeamEdit(team: Team, reloadRoster?: () => void) {
  const action = useAction({ notifyError: false });
  const refresh = useAction({ notifyError: false });
  const [refreshed, setRefreshed] = useState<Team | null>(null);
  const current = refreshed ?? team;
  const stale = action.error?.problem.staleVersion === true;

  const reload = () =>
    refresh.run(async () => {
      const data = await readTeam(team.id);
      // Read the version first: a concurrent roster change during paging will cause another conflict.
      if (!data.archived) {
        reloadRoster?.();
      }
      setRefreshed(data);
      action.clearError();
      return undefined;
    });

  return { action, refresh, reload, refreshed, current, stale, saveBlocked: stale || current.archived };
}

function TeamRefresh({
  edit,
  review,
  roster = false,
}: {
  edit: ReturnType<typeof useTeamEdit>;
  review: string;
  roster?: boolean;
}) {
  const { stale, refreshed, refresh, reload } = edit;
  const recovery = useRef<HTMLButtonElement>(null);
  const summary = useRef<HTMLParagraphElement>(null);
  useEffect(() => {
    if (stale) {
      recovery.current?.focus();
    } else if (refreshed !== null) {
      summary.current?.focus();
    }
  }, [stale, refreshed]);

  if (stale) {
    return (
      <>
        <PendingButton
          ref={recovery}
          type="button"
          pending={refresh.pending}
          pendingLabel="Refreshing…"
          onClick={() => void reload()}
        >
          {roster ? 'Refresh team and coaches' : 'Refresh team'}
        </PendingButton>
        <SaveError message={refresh.error?.message} />
      </>
    );
  }
  return refreshed === null ? null : (
    <p ref={summary} tabIndex={-1}>
      {refreshed.archived ? 'This team was archived and can no longer be changed. Close this dialog.' : review}
    </p>
  );
}

function SaveError({ message }: { message: string | undefined }) {
  return (
    <p role="alert" className={message === undefined ? 'notice' : 'notice notice-error'}>
      {message}
    </p>
  );
}
