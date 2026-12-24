import { useEffect, useState, type FormEvent } from 'react';
import { api, pagePath, type Page } from '../api/client';
import type { Member, Team } from '../api/types';
import { DataTable } from '../components/DataTable';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { usePagedList } from '../components/usePagedList';

/** Loads every member for choosing coaches; clubs are small, and the loop stops after 20 pages. */
function useAllMembers() {
  const [members, setMembers] = useState<Member[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const retry = () => {
    setFailed(false);
    setAttempt((current) => current + 1);
  };
  useEffect(() => {
    let cancelled = false;
    void (async () => {
      const all: Member[] = [];
      let cursor: string | null = null;
      for (let page = 0; page < 20; page++) {
        const { data }: { data: Page<Member> } = await api<Page<Member>>(pagePath('/members', cursor, 100));
        all.push(...data.items);
        cursor = data.nextCursor;
        if (cursor === null) {
          if (!cancelled) {
            setMembers(all);
          }
          return;
        }
      }
      throw new Error('Member list exceeded the coach selection limit.');
    })().catch(() => {
      if (!cancelled) {
        setFailed(true);
      }
    });
    return () => {
      cancelled = true;
    };
  }, [attempt]);
  return { members, failed, retry };
}

export function Teams() {
  const list = usePagedList<Team>('/teams');
  const candidates = useAllMembers();
  const names = new Map(candidates.members?.map((m) => [m.id, m.displayName]));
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
      const { data } = await api<Team>(`/teams/${team.id}/archive`, { method: 'POST', ifMatch: team.version });
      list.replace(data, (t) => t.id);
      return `${team.name} is archived.`;
    });
    setArchiving(null);
  };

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
            cell: (t) =>
              t.coachIds.length === 0
                ? 'No coaches yet'
                : t.coachIds.map((id) => names.get(id) ?? 'Unknown member').join(', '),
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
          candidates={candidates}
          onDone={(team) => {
            if (team !== undefined) {
              list.replace(team, (t) => t.id);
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
  const action = useAction();
  const [name, setName] = useState(team.name);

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
          error={action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined)}
          required
        />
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

function CoachesDialog({
  team,
  candidates,
  onDone,
}: {
  team: Team;
  candidates: ReturnType<typeof useAllMembers>;
  onDone: (team?: Team) => void;
}) {
  const action = useAction();
  const [selected, setSelected] = useState(new Set(team.coachIds));
  const members = candidates.members?.filter((member) => member.status !== 'revoked') ?? null;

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
    if (members === null) {
      return;
    }
    let updated: Team | undefined;
    const ok = await action.run(async () => {
      updated = (
        await api<Team>(`/teams/${team.id}/coaches`, {
          method: 'PUT',
          body: { memberIds: [...selected] },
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
        <fieldset>
          <legend>Choose the members who coach this team. Administrators can coach too.</legend>
          {members === null ? (
            candidates.failed ? (
              <>
                <p role="alert">Coach candidates could not be loaded. Try loading them again before saving.</p>
                <button type="button" onClick={candidates.retry}>
                  Retry loading coaches
                </button>
              </>
            ) : (
              <p role="status">Loading coach candidates…</p>
            )
          ) : null}
          {members?.length === 0 ? (
            <p>There are no members to choose from. Invite members on the Members page first.</p>
          ) : null}
          {members?.map((m) => (
            <div className="checkbox" key={m.id}>
              <input
                id={`coach-${m.id}`}
                type="checkbox"
                checked={selected.has(m.id)}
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
        {action.error?.fieldError('memberIds') === undefined ? null : (
          <p className="field-error">{action.error.fieldError('memberIds')}</p>
        )}
        <div className="dialog-actions">
          <button type="button" onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton type="submit" disabled={members === null} pending={action.pending} pendingLabel="Saving…">
            Save coaches
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}
