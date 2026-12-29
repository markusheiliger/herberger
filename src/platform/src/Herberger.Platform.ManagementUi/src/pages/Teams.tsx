import { useRef, useState, type FormEvent } from 'react';
import { api, ApiError } from '../api/client';
import type { Member, Team } from '../api/types';
import { DataTable } from '../components/DataTable';
import { CreationRecovery } from '../components/CreationRecovery';
import { ConfirmDialog, Dialog } from '../components/Dialog';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { useListResultFocus } from '../components/useListResultFocus';
import { usePagedList } from '../components/usePagedList';
import { reconcileMutation } from '../operations/reconcileMutation';
import { useCreation } from '../operations/useCreation';

export function Teams() {
  const list = usePagedList<Team>('/teams', 'teams');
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
      const path = `/teams/${team.id}`;
      const data = await reconcileMutation(
        async () => (await api<Team>(`${path}/archive`, { method: 'POST', ifMatch: team.version })).data,
        path,
        (current) => current.id === team.id && current.version > team.version && current.archived,
      );
      list.replace(data, (t) => t.id);
      list.reload();
      return `${team.name} is archived.`;
    }, `Archive ${team.name}`);
    setArchiving(null);
  };

  return (
    <>
      <PageTitle title="Teams" />
      <CreateTeamForm
        onCreated={(team) => {
          list.prepend(team);
          list.reload();
        }}
      />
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
                : `${t.coachIds.length} ${t.coachIds.length === 1 ? 'coach' : 'coaches'}`,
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
              list.replace(team, (t) => t.id);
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

function CreateTeamForm({ onCreated }: { onCreated: (team: Team) => void }) {
  const action = useCreation<{ name: string }, Team>(
    '/teams',
    (id) => `/teams/${id}`,
    (team) => {
      onCreated(team);
      return `${team.name} is created.`;
    },
    ({ name }) => `Create team ${name}`.trimEnd(),
  );
  const revision = useRef(0);
  const [name, setName] = useState('');
  const error = action.submittedValues?.name === name ? action.error : null;

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (action.pending || action.unconfirmed) {
      return;
    }
    const submitted = revision.current;
    const created = await action.create({ name });
    if (created && submitted === revision.current) {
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
          onChange={(e) => {
            revision.current++;
            setName(e.target.value);
          }}
          error={error?.fieldError('name') ?? (error?.status === 409 ? error.message : undefined)}
          required
        />
        <PendingButton type="submit" pending={action.pending} disabled={action.unconfirmed} pendingLabel="Creating…">
          Create team
        </PendingButton>
      </form>
      <CreationRecovery {...action} />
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
      const path = `/teams/${team.id}`;
      renamed = await reconcileMutation(
        async () => (await api<Team>(path, { method: 'PATCH', body: { name }, ifMatch: team.version })).data,
        path,
        (current) => current.id === team.id && current.version > team.version && current.name === name.trim(),
      );
      return `The team is now called ${renamed.name}.`;
    }, `Rename ${team.name} to ${name}`);
    if (ok) {
      onDone(renamed);
    }
  };

  return (
    <Dialog title={`Rename ${team.name}`} open pending={action.pending} onClose={() => onDone()}>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="New team name"
          value={name}
          readOnly={action.pending}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined)}
          required
        />
        {action.error && action.error.status !== 409 && action.error.fieldError('name') === undefined && (
          <p role="alert">{action.error.message}</p>
        )}
        <div className="dialog-actions">
          <button type="button" disabled={action.pending} onClick={() => onDone()}>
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
  const action = useAction();
  const members = usePagedList<Member>('/members?eligibleForCoaching=true', `eligible coaches for ${team.name}`);
  const resultRef = useRef<HTMLParagraphElement>(null);
  const controls = useListResultFocus(members, resultRef);
  const [selected, setSelected] = useState(new Set(team.coachIds));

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
    let updated: Team | undefined;
    const ok = await action.run(async () => {
      const body = { memberIds: [...selected] };
      if (body.memberIds.length > 500 || new TextEncoder().encode(JSON.stringify(body)).length > 32 * 1024) {
        const detail = 'Choose no more than 500 coaches and keep the roster within 32 KiB.';
        throw new ApiError({
          type: 'about:blank',
          title: 'The roster is too large.',
          status: 400,
          detail,
          errors: { memberIds: [detail] },
        });
      }
      const path = `/teams/${team.id}`;
      updated = await reconcileMutation(
        async () => (await api<Team>(`${path}/coaches`, { method: 'PUT', body, ifMatch: team.version })).data,
        path,
        (current) =>
          current.id === team.id &&
          current.version > team.version &&
          current.coachIds.length === selected.size &&
          current.coachIds.every((id) => selected.has(id)),
      );
      return `The coaches of ${team.name} are saved.`;
    }, `Save coaches of ${team.name}`);
    if (ok) {
      onDone(updated);
    }
  };

  return (
    <Dialog title={`Coaches of ${team.name}`} open pending={action.pending} onClose={() => onDone()}>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <fieldset disabled={action.pending} aria-busy={members.loading}>
          <legend>Choose the members who coach this team. Administrators can coach too.</legend>
          <p>Up to 500 coaches and 32 KiB per roster. {selected.size} selected.</p>
          {members.loading && <p aria-live="polite">Loading eligible members…</p>}
          {members.error !== null && (
            <p ref={resultRef} tabIndex={-1} role="alert">
              {members.error.message}
            </p>
          )}
          {!members.loading && members.items.length === 0 && members.error === null ? (
            <p ref={resultRef} tabIndex={-1}>
              There are no members to choose from. Invite members on the Members page first.
            </p>
          ) : null}
          {!members.loading && members.items.length > 0 && members.error === null && (
            <p ref={resultRef} tabIndex={-1} aria-live="polite">
              {members.items.length} eligible members loaded.
            </p>
          )}
          {members.items.map((m) => (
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
          {members.hasMore ? (
            <PendingButton
              type="button"
              pending={members.loading}
              pendingLabel="Loading eligible members…"
              onClick={controls.loadMore}
            >
              {members.error === null ? 'Load more eligible members' : 'Try loading more eligible members again'}
            </PendingButton>
          ) : members.error !== null ? (
            <button type="button" onClick={controls.retry}>
              Try again
            </button>
          ) : null}
        </fieldset>
        {action.error === null ? null : (
          <p role="alert" className="field-error">
            {action.error.fieldError('memberIds') ?? action.error.message}
          </p>
        )}
        <div className="dialog-actions">
          <button type="button" disabled={action.pending} onClick={() => onDone()}>
            Cancel
          </button>
          <PendingButton type="submit" pending={action.pending} pendingLabel="Saving…">
            Save coaches
          </PendingButton>
        </div>
      </form>
    </Dialog>
  );
}
