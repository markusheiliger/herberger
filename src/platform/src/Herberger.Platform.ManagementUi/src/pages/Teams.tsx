import { useEffect, useLayoutEffect, useRef, useState, type FormEvent, type RefObject } from 'react';
import {
  api,
  ApiError,
  isAccessDenial,
  pagePath,
  UnconfirmedMutation,
  type ApiResponse,
  type Page,
} from '../api/client';
import { withRequestDeadline } from '../api/requestDeadline';
import type { Member, Team, TeamCoach } from '../api/types';
import { AccessDeniedNotice } from '../components/AccessDeniedNotice';
import { DataTable } from '../components/DataTable';
import { Dialog } from '../components/Dialog';
import { PageContinuation } from '../components/PageContinuation';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { CreationButtons } from '../components/CreationButtons';
import { useCreation } from '../components/useCreation';
import { usePagedList } from '../components/usePagedList';

const teamKey = (team: Team) => team.id;

export function Teams() {
  const list = usePagedList('/teams', { key: teamKey });
  const [editor, setEditor] = useState<{ team: Team; kind: 'name' | 'coaches' } | null>(null);
  const [archiving, setArchiving] = useState<{ team: Team; needsCheck: boolean } | null>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);
  const uncheckedArchives = useRef(new Set<string>());

  const finishEdit = (team?: Team) => {
    if (team !== undefined) list.replace(team, teamKey);
    setEditor((current) => (current === editor ? null : current));
  };
  const updateTeam = (team: Team) => list.replace(team, teamKey);

  return (
    <>
      <PageTitle title="Teams" />
      <CreateTeamForm onCreated={list.prepend} />
      <h2 ref={listHeading} tabIndex={-1}>
        All teams
      </h2>
      <DataTable
        caption="Teams of the club"
        list={list}
        rowKey={teamKey}
        empty="There are no teams yet. Create one with the form above."
        columns={[
          { header: 'Name', cell: (t) => t.name },
          { header: 'Status', cell: (t) => (t.archived ? 'Archived' : 'Active') },
          {
            header: 'Actions',
            cell: (t) =>
              t.archived ? (
                '—'
              ) : (
                <div className="row-actions">
                  <button
                    type="button"
                    aria-label={`Rename ${t.name}`}
                    onClick={() => setEditor({ team: t, kind: 'name' })}
                  >
                    Rename
                  </button>
                  <button
                    type="button"
                    aria-label={`Edit coaches of ${t.name}`}
                    onClick={() => setEditor({ team: t, kind: 'coaches' })}
                  >
                    Edit coaches
                  </button>
                  <button
                    type="button"
                    className="danger"
                    aria-label={`Archive team ${t.name}`}
                    onClick={() => setArchiving({ team: t, needsCheck: uncheckedArchives.current.has(t.id) })}
                  >
                    Archive team
                  </button>
                </div>
              ),
          },
        ]}
      />
      {editor?.kind === 'name' ? (
        <RenameDialog
          key={editor.team.id}
          team={editor.team}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onDone={finishEdit}
        />
      ) : editor?.kind === 'coaches' ? (
        <CoachesDialog
          key={editor.team.id}
          team={editor.team}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onDone={finishEdit}
        />
      ) : null}
      {archiving !== null && (
        <ArchiveDialog
          team={archiving.team}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onDone={() => setArchiving(null)}
          needsCheck={archiving.needsCheck}
          onCheckRequired={(id, required) => {
            if (required) uncheckedArchives.current.add(id);
            else uncheckedArchives.current.delete(id);
          }}
        />
      )}
    </>
  );
}

function CreateTeamForm({ onCreated }: { onCreated: (team: Team) => void }) {
  const [name, setName] = useState('');
  const created = (team: Team, submitted: { name: string }) => {
    onCreated(team);
    setName((current) => (current === submitted.name ? '' : current));
    return `${team.name} is created.`;
  };
  const action = useCreation({
    path: '/teams',
    lookup: readTeam,
    onCreated: created,
    onRecovered: created,
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    action.submit({ name });
  };

  return (
    <section aria-labelledby="create-team-heading">
      <h2 id="create-team-heading">Create a team</h2>
      <form onSubmit={submit} noValidate>
        <TextField
          label="Team name"
          value={name}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={action.error?.fieldError('name') ?? (action.error?.status === 409 ? action.error.message : undefined)}
          required
        />
        <CreationButtons
          action={action}
          submitLabel="Create team"
          pendingLabel="Creating…"
          checkLabel="Check team"
          checkingLabel="Checking team…"
          retryLabel="Retry team creation"
        />
      </form>
    </section>
  );
}

interface TeamEditProps {
  team: Team;
  focusFallback: RefObject<HTMLHeadingElement | null>;
  onDone: (team?: Team) => void;
  onCurrent: (team: Team) => void;
}

function ArchiveDialog({
  team,
  focusFallback,
  onCurrent,
  onDone,
  needsCheck,
  onCheckRequired,
}: TeamEditProps & { needsCheck: boolean; onCheckRequired: (id: string, required: boolean) => void }) {
  const action = useAction({ inlineErrors: true });
  const [current, setCurrent] = useState(team);
  const [step, setStep] = useState<'confirm' | 'check' | 'review'>(needsCheck ? 'check' : 'confirm');
  const denial = isAccessDenial(action.error) ? action.error : null;

  const finish = (archived: Team) => {
    onCurrent(archived);
    onDone();
    return `${archived.name} is archived.`;
  };

  const check = async () => {
    const { latest } = await readTeamState(team.id).catch((error) => {
      if (isAccessDenial(error)) throw error;
      throw new UnconfirmedMutation('The current team could not be checked. Use Check current team to try again.');
    });
    if (latest === undefined) {
      throw new UnconfirmedMutation('The team could not be found. Use Check current team to try again.');
    }
    onCheckRequired(team.id, false);
    if (latest.archived) return finish(latest);
    onCurrent(latest);
    setCurrent(latest);
    setStep('review');
  };

  const submit = () => {
    if (action.pending || denial !== null) return;
    void action.run(async () => {
      if (step === 'check') return check();
      let archived: Team;
      try {
        ({ data: archived } = await api<Team>(`/teams/${team.id}/archive`, {
          method: 'POST',
          ifMatch: current.version,
        }));
      } catch (error) {
        const staleVersion = error instanceof ApiError && (error.status === 409 || error.status === 412);
        if (!(error instanceof UnconfirmedMutation) && !staleVersion) throw error;
        onCheckRequired(team.id, true);
        setStep('check');
        return check();
      }
      return finish(archived);
    });
  };

  const cancel = () => {
    if (!action.pending) onDone();
  };

  return (
    <Dialog title="Archive team" open onClose={cancel} focusFallback={focusFallback}>
      <p>Archive {current.name}? Its coaches no longer see the team or its matches and videos. Nothing is deleted.</p>
      <p role="status">
        {denial !== null
          ? step === 'check' && 'The archive could not be confirmed.'
          : step === 'check'
            ? 'Check the current team before trying to archive it again.'
            : step === 'review'
              ? 'The team is still active. Review the current team and confirm if you still want to archive it.'
              : null}
      </p>
      {denial !== null ? (
        <TeamAccessDenied error={denial} resource="the current team" />
      ) : (
        <div role="alert">{action.error !== null && <p className="field-error">{action.error.message}</p>}</div>
      )}
      <div className="dialog-actions">
        <button type="button" data-initial-focus disabled={action.pending} onClick={cancel}>
          Cancel
        </button>
        {denial === null && (
          <PendingButton
            type="button"
            className={step === 'check' ? undefined : 'danger'}
            pending={action.pending}
            pendingLabel={step === 'check' ? 'Checking team…' : 'Archiving…'}
            onClick={submit}
          >
            {step === 'check' ? 'Check current team' : 'Archive team'}
          </PendingButton>
        )}
      </div>
    </Dialog>
  );
}

function TeamAccessDenied({ error, resource }: { error: ApiError; resource: string }) {
  const notice = useRef<HTMLParagraphElement>(null);
  useLayoutEffect(() => {
    const focused = document.activeElement;
    if (focused === document.body || focused === notice.current?.closest('dialog')) notice.current?.focus();
  }, []);
  return <AccessDeniedNotice ref={notice} error={error} resource={resource} />;
}

async function readTeam(id: string, signal: AbortSignal): Promise<Team | undefined> {
  try {
    return (await api<Team>(`/teams/${id}`, { signal })).data;
  } catch (error) {
    if (!(error instanceof ApiError) || error.status !== 404) throw error;
  }
}

class RosterChanged extends Error {}

async function readCoaches(team: Team, signal: AbortSignal) {
  const assignments: TeamCoach[] = [];
  const seen = new Set<string>();
  let cursor: string | null = null;
  do {
    signal.throwIfAborted();
    const { data: page }: ApiResponse<Page<TeamCoach>> = await api(pagePath(`/teams/${team.id}/coaches`, cursor), {
      signal,
    });
    assignments.push(...page.items);
    cursor = page.nextCursor;
    if (cursor !== null) {
      if (seen.has(cursor)) throw new Error('The assignments returned a repeated page.');
      seen.add(cursor);
    }
  } while (cursor !== null);
  // Roster pages have no version of their own; bracket the traversal with exact team reads.
  signal.throwIfAborted();
  if ((await readTeam(team.id, signal))?.version !== team.version) throw new RosterChanged();
  return assignments;
}

function readTeamState(id: string, includeCoaches = false, controller = new AbortController()) {
  return withRequestDeadline(
    async (signal) => {
      const latest = await readTeam(id, signal);
      const coaches =
        includeCoaches && latest !== undefined && !latest.archived ? await readCoaches(latest, signal) : [];
      return { latest, coaches };
    },
    controller,
    new Error('Checking the team timed out.'),
  );
}

function useTeamEdit({ team, onCurrent, onDone }: TeamEditProps, edit: 'name' | 'coaches') {
  const action = useAction({ inlineErrors: true });
  const check = useAction({ inlineErrors: true });
  const locked = useRef(false);
  const [current, setCurrent] = useState<Team | undefined>(team);
  const [review, setReview] = useState('');
  const unconfirmed = action.error instanceof UnconfirmedMutation;
  const denial = [check.error, action.error].find(isAccessDenial) ?? null;
  const canCheck = denial === null && (unconfirmed || action.error?.status === 409 || action.error?.status === 412);

  const loadCurrent = async () => {
    const { latest, coaches } = await readTeamState(team.id, edit === 'coaches');
    setCurrent(latest);
    if (latest !== undefined) onCurrent(latest);
    const summary =
      edit === 'name'
        ? `Current team name: ${latest?.name}.`
        : `Current coaches: ${coaches.map((coach) => coach.displayName).join(', ') || 'none'}.`;
    setReview(
      latest === undefined || latest.archived
        ? 'This team is no longer editable. Close this dialog to return to the list.'
        : `${summary} Your edits are still here. Review them before saving again.`,
    );
    return { latest, coaches };
  };

  const checkCurrent = async () => {
    if (locked.current || !canCheck) return;
    locked.current = true;
    try {
      await check.run(async () => {
        setReview('');
        await loadCurrent();
        return undefined;
      });
    } finally {
      locked.current = false;
    }
  };

  const cancel = () => {
    if (!locked.current) onDone();
  };

  const save = async (
    work: () => Promise<Team>,
    matches: (latest: Team, coaches: TeamCoach[]) => boolean,
    success: (updated: Team) => string,
  ) => {
    if (locked.current) return;
    locked.current = true;
    try {
      setReview('');
      let updated: Team | undefined;
      const ok = await action.run(async () => {
        try {
          updated = await work();
        } catch (error) {
          if (!(error instanceof UnconfirmedMutation)) throw error;
          const { latest, coaches } = await loadCurrent().catch((caught) => {
            if (isAccessDenial(caught)) throw caught;
            throw new UnconfirmedMutation(
              caught instanceof RosterChanged
                ? 'The save could not be confirmed because the team changed during the check. Check current team before saving again.'
                : 'The save could not be confirmed. Check current team before saving again.',
            );
          });
          if (latest === undefined || latest.archived || !matches(latest, coaches)) {
            throw new UnconfirmedMutation('The save could not be confirmed. Review the current team and your draft.');
          }
          updated = latest;
        }
        return success(updated);
      });
      if (ok) onDone(updated);
    } finally {
      locked.current = false;
    }
  };

  const blocked =
    denial !== null ||
    current === undefined ||
    current.archived ||
    check.pending ||
    (unconfirmed && review === '') ||
    (edit === 'coaches' && canCheck && (review === '' || check.error !== null));
  return {
    action,
    check,
    checkCurrent,
    canCheck,
    denial,
    current,
    setCurrent,
    review,
    save,
    blocked,
    cancel,
    busy: action.pending || check.pending,
  };
}

function TeamSaveFeedback({ edit }: { edit: ReturnType<typeof useTeamEdit> }) {
  if (edit.denial !== null) return <TeamAccessDenied error={edit.denial} resource="the current team" />;
  return (
    <>
      <div role="alert">
        {edit.action.error !== null ? <p className="field-error">{edit.action.error.message}</p> : null}
        {edit.check.error !== null && edit.canCheck ? (
          <p className="field-error">The current team could not be checked. Try checking again before saving.</p>
        ) : null}
      </div>
      {edit.canCheck ? (
        <>
          <PendingButton
            type="button"
            pending={edit.check.pending}
            pendingLabel="Checking team…"
            onClick={() => void edit.checkCurrent()}
          >
            Check current team
          </PendingButton>
          <p role="status">{edit.review}</p>
        </>
      ) : null}
    </>
  );
}

function RenameDialog(props: TeamEditProps) {
  const { team } = props;
  const edit = useTeamEdit(props, 'name');
  const { action, current } = edit;
  const [name, setName] = useState(team.name);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (edit.blocked || action.pending || current === undefined) return;
    await edit.save(
      async () =>
        (await api<Team>(`/teams/${team.id}`, { method: 'PATCH', body: { name }, ifMatch: current.version })).data,
      (latest) => latest.name === name.trim(),
      (updated) => `The team is now called ${updated.name}.`,
    );
  };

  return (
    <Dialog title={`Rename ${team.name}`} open onClose={edit.cancel} focusFallback={props.focusFallback}>
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="New team name"
          value={name}
          readOnly={action.pending || edit.denial !== null}
          maxLength={120}
          onChange={(e) => setName(e.target.value)}
          error={action.error?.fieldError('name')}
          required
        />
        <div className="dialog-actions">
          <button type="button" disabled={edit.busy} onClick={edit.cancel}>
            Cancel
          </button>
          {edit.denial === null && (
            <PendingButton type="submit" aria-disabled={edit.blocked} pending={action.pending} pendingLabel="Saving…">
              Save name
            </PendingButton>
          )}
        </div>
        <TeamSaveFeedback edit={edit} />
      </form>
    </Dialog>
  );
}

function CoachesDialog(props: TeamEditProps) {
  const { team } = props;
  const edit = useTeamEdit(props, 'coaches');
  const { setCurrent } = edit;
  const [assignments, setAssignments] = useState<TeamCoach[] | null>(null);
  const [failure, setFailure] = useState<string | ApiError>('');
  const [attempt, setAttempt] = useState(0);
  const cancel = useRef<HTMLButtonElement>(null);
  const restoreCancel = useRef(false);
  useLayoutEffect(() => {
    if (restoreCancel.current && document.activeElement === document.body) cancel.current?.focus();
    restoreCancel.current = false;
  }, [assignments]);
  useEffect(() => {
    const request = new AbortController();
    let cancelled = false;
    void (async () => {
      const { latest, coaches } = await readTeamState(team.id, true, request);
      if (!cancelled) {
        if (latest === undefined || latest.archived) {
          setFailure('This team is no longer editable. Close this dialog to return to the list.');
          return;
        }
        restoreCancel.current = document.activeElement === cancel.current;
        setCurrent(latest);
        setAssignments(coaches);
      }
    })().catch((error) => {
      if (!cancelled) {
        setFailure(
          isAccessDenial(error)
            ? error
            : error instanceof RosterChanged
              ? 'The team changed while assignments were loading. Retry assignments to load the current roster.'
              : 'The assigned coaches could not be loaded. Try again before editing them.',
        );
      }
    });
    return () => {
      cancelled = true;
      request.abort();
    };
  }, [attempt, setCurrent, team.id]);

  const denied = typeof failure !== 'string';
  return (
    <Dialog title={`Coaches of ${team.name}`} open onClose={edit.cancel} focusFallback={props.focusFallback}>
      {assignments !== null ? (
        <CoachesForm team={team} edit={edit} assignments={assignments} cancelRef={cancel} />
      ) : (
        <>
          {denied ? (
            <TeamAccessDenied error={failure} resource="assigned coaches" />
          ) : failure ? (
            <>
              <p role="alert">{failure}</p>
              <button
                type="button"
                onClick={(event) => {
                  if (document.activeElement === event.currentTarget) cancel.current?.focus();
                  setFailure('');
                  setAttempt((value) => value + 1);
                }}
              >
                Retry assignments
              </button>
            </>
          ) : (
            <p role="status">Loading assigned coaches…</p>
          )}
          <div className="dialog-actions">
            <button ref={cancel} type="button" data-initial-focus onClick={edit.cancel}>
              Cancel
            </button>
            {!denied && (
              <button type="button" disabled>
                Save coaches
              </button>
            )}
          </div>
        </>
      )}
    </Dialog>
  );
}

function CoachesForm({
  assignments,
  team,
  edit,
  cancelRef,
}: {
  assignments: TeamCoach[];
  team: Team;
  edit: ReturnType<typeof useTeamEdit>;
  cancelRef: RefObject<HTMLButtonElement | null>;
}) {
  const { action, current } = edit;
  const members = usePagedList<Member>('/members?eligibleForCoaching=true');
  const [selected, setSelected] = useState(new Set(assignments.map((assignment) => assignment.memberId)));
  const firstNewMember = useRef<HTMLInputElement>(null);
  const picker = useRef<HTMLFieldSetElement>(null);
  const emptyPicker = useRef<HTMLParagraphElement>(null);
  const accessNotice = useRef<HTMLParagraphElement>(null);
  const focusedMember = useRef<HTMLInputElement>(null);
  const focusIndex = members.appended === null ? 0 : !members.hasMore ? members.items.length - members.appended : -1;
  const membersUnavailable = members.loading || members.error !== null;

  useLayoutEffect(() => {
    if (members.accessDenied && focusedMember.current !== null && !focusedMember.current.isConnected) {
      focusedMember.current = null;
      if (document.activeElement === document.body) accessNotice.current?.focus();
    }
  }, [members.accessDenied]);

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
    if (membersUnavailable || edit.blocked || action.pending || current === undefined) {
      return;
    }

    await edit.save(
      async () =>
        (
          await api<Team>(`/teams/${team.id}/coaches`, {
            method: 'PUT',
            body: { memberIds: [...selected] },
            ifMatch: current.version,
          })
        ).data,
      (latest, coaches) =>
        latest.version === current.version + 1 &&
        latest.coachAssignmentVersion === latest.version &&
        coaches.length === selected.size &&
        coaches.every((coach) => selected.has(coach.memberId)),
      (updated) => `The coaches of ${updated.name} are saved.`,
    );
  };

  return (
    <form onSubmit={(event) => void submit(event)} noValidate>
      <fieldset ref={picker} tabIndex={-1} disabled={action.pending || edit.denial !== null}>
        <legend>Choose the members who coach this team. Administrators can coach too.</legend>
        {!members.loading && members.error === null && members.items.length === 0 ? (
          <p ref={emptyPicker} tabIndex={-1}>
            There are no members to choose from. Invite members on the Members page first.
          </p>
        ) : null}
        {members.items.map((m, index) => (
          <div className="checkbox" key={m.id}>
            <input
              id={`coach-${m.id}`}
              type="checkbox"
              ref={index === focusIndex ? firstNewMember : undefined}
              checked={selected.has(m.id)}
              onFocus={(event) => {
                focusedMember.current = event.currentTarget;
              }}
              onBlur={(event) => {
                if (event.relatedTarget !== null && event.relatedTarget !== document.body) focusedMember.current = null;
              }}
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
      <PageContinuation
        list={members}
        loadingLabel="Loading eligible members…"
        loadLabel="Load more members"
        retryLabel="Retry members"
        firstPageRetryLabel="Retry members"
        firstPageLoadedLabel="Eligible members loaded."
        firstPageEmptyLabel="No eligible members found."
        disabled={action.pending || edit.denial !== null}
        focusAfterLastPage={() =>
          (accessNotice.current ?? firstNewMember.current ?? emptyPicker.current ?? picker.current)?.focus()
        }
      >
        {members.error !== null &&
          (members.accessDenied ? (
            <AccessDeniedNotice ref={accessNotice} error={members.error} resource="eligible members" />
          ) : (
            <p role="alert">Eligible members could not be loaded. Try again to continue choosing coaches.</p>
          ))}
      </PageContinuation>
      {action.error?.fieldError('memberIds') === undefined ? null : (
        <p className="field-error">{action.error.fieldError('memberIds')}</p>
      )}
      <div className="dialog-actions">
        <button ref={cancelRef} type="button" disabled={edit.busy} onClick={edit.cancel}>
          Cancel
        </button>
        {edit.denial === null && (
          <PendingButton
            type="submit"
            disabled={membersUnavailable}
            aria-disabled={edit.blocked}
            pending={action.pending}
            pendingLabel="Saving…"
          >
            Save coaches
          </PendingButton>
        )}
      </div>
      <TeamSaveFeedback edit={edit} />
    </form>
  );
}
