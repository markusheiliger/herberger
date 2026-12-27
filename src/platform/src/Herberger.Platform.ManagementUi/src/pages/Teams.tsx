import {
  useCallback,
  useEffect,
  useId,
  useLayoutEffect,
  useRef,
  useState,
  type FormEvent,
  type ReactNode,
  type RefObject,
} from 'react';
import {
  api,
  ApiError,
  isAccessDenial,
  isMutationAccessDenial,
  pagePath,
  UnconfirmedMutation,
  withReadDeadline,
  type ManagementRead,
  type Page,
} from '../api/client';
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
const checkingTeam = 'Checking team…';
const missingTeamMessage = 'This team could not be found. Close this dialog to return to the list.';

function isTeamNotFound(error: unknown) {
  return (
    error instanceof ApiError &&
    error.status === 404 &&
    error.problem.type === 'https://herberger.app/problems/not-found'
  );
}

export function Teams() {
  const list = usePagedList('/teams', { key: teamKey });
  const [unavailableTeams, setUnavailableTeams] = useState<ReadonlyMap<string, Team | undefined>>(new Map());
  const markUnavailable = useCallback((id: string, latest: Team | undefined) => {
    setUnavailableTeams((current) => new Map(current).set(id, latest));
  }, []);
  const [editor, setEditor] = useState<{ team: Team; kind: 'name' | 'coaches' } | null>(null);
  const [archiving, setArchiving] = useState<{ team: Team; needsCheck: boolean } | null>(null);
  const listHeading = useRef<HTMLHeadingElement>(null);
  const uncheckedArchives = useRef(new Set<string>());

  if (list.accessDenied) {
    if (editor !== null) setEditor(null);
    if (archiving !== null) setArchiving(null);
  }

  const finishEdit = (team?: Team) => {
    if (team !== undefined) list.replace(team, teamKey);
    setEditor((current) => (current === editor ? null : current));
  };
  const updateTeam = (team: Team) => list.replace(team, teamKey);
  // A page requested before the team was confirmed unavailable can still contain an obsolete active row.
  const items = list.items.flatMap((team) => {
    if (!unavailableTeams.has(team.id)) return [team];
    const latest = unavailableTeams.get(team.id);
    return latest === undefined ? [] : [latest];
  });

  return (
    <>
      <PageTitle title="Teams" />
      <CreateTeamForm onCreated={list.prepend} isDenied={list.isDenied} blocked={list.accessDenied === true} />
      <h2 ref={listHeading} tabIndex={-1}>
        All teams
      </h2>
      <DataTable
        caption="Teams of the club"
        list={{ ...list, items }}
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
          isDenied={list.isDenied}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onUnavailable={markUnavailable}
          onDone={finishEdit}
        />
      ) : editor?.kind === 'coaches' ? (
        <CoachesDialog
          key={editor.team.id}
          team={editor.team}
          isDenied={list.isDenied}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onUnavailable={markUnavailable}
          onDone={finishEdit}
        />
      ) : null}
      {archiving !== null && (
        <ArchiveDialog
          team={archiving.team}
          isDenied={list.isDenied}
          focusFallback={listHeading}
          onCurrent={updateTeam}
          onUnavailable={markUnavailable}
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

function CreateTeamForm({
  onCreated,
  isDenied,
  blocked,
}: {
  onCreated: (team: Team) => void;
  isDenied: () => boolean;
  blocked: boolean;
}) {
  const [name, setName] = useState('');
  const created = (team: Team, submitted: { name: string }) => {
    onCreated(team);
    setName((current) => (current === submitted.name ? '' : current));
    return `${team.name} is created.`;
  };
  const action = useCreation({
    path: '/teams',
    draft: { name },
    lookup: readTeam,
    onCreated: created,
    onRecovered: created,
    isDenied,
    conflictField: 'name',
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    action.submit();
  };

  return (
    <section aria-labelledby="create-team-heading">
      <h2 id="create-team-heading">Create a team</h2>
      <form onSubmit={submit} noValidate>
        <TextField
          label="Team name"
          value={name}
          maxLength={120}
          onChange={(e) => {
            action.editField('name', e.target.value);
            setName(e.target.value);
          }}
          error={action.fieldErrors.get('name')}
          required
        />
        <CreationButtons
          action={action}
          blocked={blocked}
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

interface TeamDialogActions {
  team: Team;
  isDenied: () => boolean;
  focusFallback: RefObject<HTMLHeadingElement | null>;
  onDone: (team?: Team) => void;
  onCurrent: (team: Team) => void;
  onUnavailable: (id: string, latest: Team | undefined) => void;
}

function ArchiveDialog({
  team,
  isDenied,
  focusFallback,
  onCurrent,
  onUnavailable,
  onDone,
  needsCheck,
  onCheckRequired,
}: TeamDialogActions & { needsCheck: boolean; onCheckRequired: (id: string, required: boolean) => void }) {
  const action = useAction({ inlineErrors: true, isDenied });
  const [current, setCurrent] = useState(team);
  const [step, setStep] = useState<'confirm' | 'check' | 'review' | 'missing'>(needsCheck ? 'check' : 'confirm');
  const denial = (step === 'check' ? isAccessDenial(action.error) : isMutationAccessDenial(action.error))
    ? action.error
    : null;
  const pendingLabel = step === 'check' ? checkingTeam : 'Archiving…';

  const confirmMissing = () => {
    onCheckRequired(team.id, false);
    onUnavailable(team.id, undefined);
    setStep('missing');
  };

  const finish = (archived: Team) => {
    onCurrent(archived);
    onDone();
    return `${archived.name} is archived.`;
  };

  const check = async () => {
    if (isDenied()) return;
    const { latest } = await readTeamState(team.id, false, isDenied).catch((error) => {
      if (isAccessDenial(error)) throw error;
      throw new UnconfirmedMutation('The current team could not be checked. Use Check current team to try again.');
    });
    if (isDenied()) return;
    if (latest === undefined) {
      confirmMissing();
      return;
    }
    onCheckRequired(team.id, false);
    if (latest.archived) return finish(latest);
    onCurrent(latest);
    setCurrent(latest);
    setStep('review');
  };

  const submit = () => {
    if (isDenied() || action.pending || denial !== null || step === 'missing') return;
    void action.run(async () => {
      if (step === 'check') return check();
      let archived: Team;
      try {
        ({ data: archived } = await api<Team>(`/teams/${team.id}/archive`, {
          method: 'POST',
          ifMatch: current.version,
        }));
      } catch (error) {
        if (isDenied()) return;
        if (isTeamNotFound(error)) {
          confirmMissing();
          return;
        }
        const staleVersion = error instanceof ApiError && (error.status === 409 || error.status === 412);
        if (!(error instanceof UnconfirmedMutation) && !staleVersion) throw error;
        onCheckRequired(team.id, true);
        setStep('check');
        return check();
      }
      if (isDenied()) return;
      return finish(archived);
    });
  };

  const cancel = () => {
    if (!action.pending) onDone();
  };

  return (
    <TeamDialog
      title="Archive team"
      deniedTitle="Archive team"
      denial={denial}
      denialContext={step === 'check' ? 'The archive could not be confirmed.' : undefined}
      unavailable={step === 'missing' ? missingTeamMessage : null}
      onClose={cancel}
      focusFallback={focusFallback}
    >
      <p>
        Archive {current.name}? Its coaches no longer see the team or its matches and videos. Any active analyses are
        withdrawn, and their jobs lose Platform access immediately. Nothing is deleted.
      </p>
      <p role="status">
        {action.pending
          ? null
          : step === 'check'
            ? 'Check the current team before trying to archive it again.'
            : step === 'review'
              ? 'The team is still active. Review the current team and confirm if you still want to archive it.'
              : null}
      </p>
      <div role="alert">{action.error !== null && <p className="field-error">{action.error.message}</p>}</div>
      <div className="dialog-actions">
        <button type="button" data-initial-focus disabled={action.pending} onClick={cancel}>
          Cancel
        </button>
        <PendingButton
          type="button"
          className={step === 'check' ? undefined : 'danger'}
          pending={action.pending}
          pendingLabel={pendingLabel}
          pendingAnnouncement={pendingLabel}
          onClick={submit}
        >
          {step === 'check' ? 'Check current team' : 'Archive team'}
        </PendingButton>
      </div>
    </TeamDialog>
  );
}

function TeamDialog({
  title,
  deniedTitle,
  denial,
  denialContext,
  unavailable,
  onClose,
  focusFallback,
  children,
}: {
  title: string;
  deniedTitle: string;
  denial: ApiError | null;
  denialContext?: string | undefined;
  unavailable: string | null;
  onClose: () => void;
  focusFallback: TeamDialogActions['focusFallback'];
  children: ReactNode;
}) {
  const close = useRef<HTMLButtonElement>(null);
  const closeOnly = denial !== null || unavailable !== null;
  useLayoutEffect(() => {
    if (!closeOnly) return;
    const focused = document.activeElement;
    if (focused === document.body || focused === close.current?.closest('dialog')) close.current?.focus();
  }, [closeOnly]);
  return (
    <Dialog title={denial === null ? title : deniedTitle} open onClose={onClose} focusFallback={focusFallback}>
      <div aria-live="assertive">
        {denial === null && unavailable !== null && <p className="field-error">{unavailable}</p>}
      </div>
      {!closeOnly ? (
        children
      ) : (
        <>
          {denial !== null && <AccessDeniedNotice error={denial} resource="team details" context={denialContext} />}
          <div className="dialog-actions">
            <button ref={close} type="button" onClick={onClose}>
              Close
            </button>
          </div>
        </>
      )}
    </Dialog>
  );
}

async function readTeam(id: string, read: ManagementRead): Promise<Team | undefined> {
  try {
    return (await read<Team>(`/teams/${id}`)).data;
  } catch (error) {
    if (!(error instanceof ApiError) || error.status !== 404) throw error;
  }
}

class RosterChanged extends Error {}

async function readCoaches(team: Team, read: ManagementRead) {
  const assignments: TeamCoach[] = [];
  const seen = new Set<string>();
  let cursor: string | null = null;
  do {
    const page: Page<TeamCoach> = (await read<Page<TeamCoach>>(pagePath(`/teams/${team.id}/coaches`, cursor))).data;
    assignments.push(...page.items);
    cursor = page.nextCursor;
    if (cursor !== null) {
      if (seen.has(cursor)) throw new Error('The assignments returned a repeated page.');
      seen.add(cursor);
    }
  } while (cursor !== null);
  return assignments;
}

function readTeamState(
  id: string,
  includeCoaches: boolean,
  isDenied: () => boolean,
  controller = new AbortController(),
) {
  return withReadDeadline(
    async (request) => {
      const read: ManagementRead = (path) => {
        if (isDenied()) throw new DOMException('Team list access was denied.', 'AbortError');
        return request(path);
      };
      const latest = await readTeam(id, read);
      const coaches: TeamCoach[] = [];
      if (!includeCoaches || latest === undefined || latest.archived) return { latest, coaches };
      const assignments = await readCoaches(latest, read).catch((error) => {
        if (error instanceof ApiError && error.status === 404) return error;
        throw error;
      });
      // Roster pages have no version of their own; bracket the traversal with exact team reads.
      const checked = await readTeam(id, read);
      if (checked === undefined || checked.archived) return { latest: checked, coaches };
      if (assignments instanceof ApiError) throw assignments;
      if (checked.version !== latest.version) throw new RosterChanged();
      return { latest, coaches: assignments };
    },
    controller,
    new Error('Checking the team timed out.'),
  );
}

function useTeamEdit(
  { team, isDenied, onCurrent, onUnavailable, onDone }: TeamDialogActions,
  edit: 'name' | 'coaches',
) {
  const action = useAction({ inlineErrors: true, isDenied });
  const check = useAction({ inlineErrors: true, isDenied });
  const locked = useRef(false);
  const [current, setCurrent] = useState<Team | undefined>(team);
  const [review, setReview] = useState('');
  const [reconcilingSave, setReconcilingSave] = useState(false);
  const [saveCheckDenial, setSaveCheckDenial] = useState<ApiError | null>(null);
  const unconfirmed = action.error instanceof UnconfirmedMutation;
  const denial =
    saveCheckDenial ??
    (isAccessDenial(check.error) ? check.error : null) ??
    (isMutationAccessDenial(action.error) ? action.error : null);
  const unavailable =
    current === undefined
      ? missingTeamMessage
      : current.archived
        ? 'This team is archived. Close this dialog to return to the list.'
        : null;
  const canCheck =
    denial === null &&
    unavailable === null &&
    (unconfirmed || action.error?.status === 409 || action.error?.status === 412);
  const confirmUnavailable = useCallback(
    (latest: Team | undefined) => {
      setCurrent(latest);
      onUnavailable(team.id, latest);
    },
    [onUnavailable, team.id],
  );

  const loadCurrent = async () => {
    if (isDenied()) return;
    const { latest, coaches } = await readTeamState(team.id, edit === 'coaches', isDenied);
    if (isDenied()) return;
    if (latest === undefined || latest.archived) {
      confirmUnavailable(latest);
      return;
    }
    setCurrent(latest);
    onCurrent(latest);
    const summary =
      edit === 'name'
        ? `Current team name: ${latest.name}.`
        : `Current coaches: ${coaches.map((coach) => coach.displayName).join(', ') || 'none'}.`;
    setReview(`${summary} Your edits are still here. Review them before saving again.`);
    return { latest, coaches };
  };

  const checkCurrent = async () => {
    if (isDenied() || locked.current || !canCheck) return;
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
    submitted: Readonly<Record<string, unknown>>,
    work: () => Promise<Team>,
    matches: (latest: Team, coaches: TeamCoach[]) => boolean,
    success: (updated: Team) => string,
  ) => {
    if (isDenied() || locked.current || unavailable !== null) return;
    locked.current = true;
    try {
      setReview('');
      let updated: Team | undefined;
      const ok = await action.run(
        async () => {
          try {
            updated = await work();
          } catch (error) {
            if (isDenied()) return;
            if (isTeamNotFound(error)) {
              confirmUnavailable(undefined);
              return;
            }
            const conflict =
              error instanceof ApiError &&
              error.status === 409 &&
              error.problem.type === 'https://herberger.app/problems/conflict';
            if (!conflict && !(error instanceof UnconfirmedMutation)) throw error;
            setReconcilingSave(true);
            // Archived teams, duplicate names and stale versions share the same conflict type.
            const read = conflict ? readTeamState(team.id, false, isDenied) : loadCurrent();
            const result = await read.catch((caught) => {
              if (isDenied()) return;
              if (isAccessDenial(caught)) {
                setSaveCheckDenial(caught);
                throw caught;
              }
              throw new UnconfirmedMutation(
                conflict
                  ? 'The save was rejected, and the current team could not be checked. Use Check current team to try again.'
                  : caught instanceof RosterChanged
                    ? 'The save could not be confirmed because the team changed during the check. Check current team before saving again.'
                    : 'The save could not be confirmed. Check current team before saving again.',
              );
            });
            if (result === undefined || isDenied()) return;
            const { latest, coaches } = result;
            if (conflict) {
              if (latest !== undefined && !latest.archived) throw error;
              confirmUnavailable(latest);
              return;
            }
            if (!matches(latest, coaches)) {
              throw new UnconfirmedMutation('The save could not be confirmed. Review the current team and your draft.');
            }
            updated = latest;
          }
          return success(updated);
        },
        { submitted },
      );
      if (ok && updated !== undefined && !isDenied()) onDone(updated);
    } finally {
      setReconcilingSave(false);
      locked.current = false;
    }
  };

  const blocked =
    denial !== null ||
    unavailable !== null ||
    check.pending ||
    (unconfirmed && review === '') ||
    (edit === 'coaches' && canCheck && (review === '' || check.error !== null));
  return {
    action,
    check,
    checkCurrent,
    canCheck,
    denial,
    unavailable,
    current,
    setCurrent,
    confirmUnavailable,
    review,
    save,
    savePendingLabel: reconcilingSave ? checkingTeam : 'Saving…',
    blocked,
    cancel,
    busy: action.pending || check.pending,
  };
}

function TeamSaveFeedback({ edit }: { edit: ReturnType<typeof useTeamEdit> }) {
  const { requestError, fieldErrors } = edit.action;
  const checkFailed = edit.canCheck && edit.check.error !== null;
  return (
    <>
      <div role="alert">
        {requestError !== null && <p className="field-error">{requestError}</p>}
        {fieldErrors.size > 0 && <p className="visually-hidden">{[...fieldErrors.values()].join(' ')}</p>}
        {checkFailed ? (
          <p className="field-error">The current team could not be checked. Try checking again before saving.</p>
        ) : null}
      </div>
      {edit.canCheck ? (
        <>
          <PendingButton
            type="button"
            pending={edit.check.pending}
            pendingLabel={checkingTeam}
            pendingAnnouncement={checkingTeam}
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

function RenameDialog(props: TeamDialogActions) {
  const { team } = props;
  const edit = useTeamEdit(props, 'name');
  const { action, current } = edit;
  const [name, setName] = useState(team.name);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (edit.blocked || action.pending || current === undefined) return;
    const submitted = { name };
    await edit.save(
      submitted,
      async () =>
        (await api<Team>(`/teams/${team.id}`, { method: 'PATCH', body: submitted, ifMatch: current.version })).data,
      (latest) => latest.name === name.trim(),
      (updated) => `The team is now called ${updated.name}.`,
    );
  };

  return (
    <TeamDialog
      title={`Rename ${team.name}`}
      deniedTitle="Rename team"
      denial={edit.denial}
      unavailable={edit.unavailable}
      onClose={edit.cancel}
      focusFallback={props.focusFallback}
    >
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="New team name"
          value={name}
          readOnly={action.pending}
          maxLength={120}
          onChange={(e) => {
            action.editField('name', e.target.value);
            setName(e.target.value);
          }}
          error={action.fieldErrors.get('name')}
          required
        />
        <div className="dialog-actions">
          <button type="button" disabled={edit.busy} onClick={edit.cancel}>
            Cancel
          </button>
          <PendingButton
            type="submit"
            aria-disabled={edit.blocked}
            pending={action.pending}
            pendingLabel={edit.savePendingLabel}
            pendingAnnouncement={edit.savePendingLabel}
          >
            Save name
          </PendingButton>
        </div>
        <TeamSaveFeedback edit={edit} />
      </form>
    </TeamDialog>
  );
}

function CoachesDialog(props: TeamDialogActions) {
  const { team, isDenied } = props;
  const edit = useTeamEdit(props, 'coaches');
  const { confirmUnavailable, setCurrent } = edit;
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
      const { latest, coaches } = await readTeamState(team.id, true, isDenied, request);
      if (!cancelled && !isDenied()) {
        if (latest === undefined || latest.archived) {
          confirmUnavailable(latest);
          return;
        }
        restoreCancel.current = document.activeElement === cancel.current;
        setCurrent(latest);
        setAssignments(coaches);
      }
    })().catch((error) => {
      if (!cancelled && !isDenied()) {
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
  }, [attempt, confirmUnavailable, isDenied, setCurrent, team.id]);

  const denial = typeof failure === 'string' ? edit.denial : failure;
  return (
    <TeamDialog
      title={`Coaches of ${team.name}`}
      deniedTitle="Edit coaches"
      denial={denial}
      unavailable={edit.unavailable}
      onClose={edit.cancel}
      focusFallback={props.focusFallback}
    >
      {assignments !== null ? (
        <CoachesForm team={team} edit={edit} assignments={assignments} cancelRef={cancel} />
      ) : (
        <>
          {typeof failure === 'string' && failure ? (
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
            <button type="button" disabled>
              Save coaches
            </button>
          </div>
        </>
      )}
    </TeamDialog>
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
  const errorId = useId();
  const selectionError = action.fieldErrors.get('memberIds');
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

  const toggle = (id: string, checked: boolean) => {
    const next = new Set(selected);
    if (checked) {
      next.add(id);
    } else {
      next.delete(id);
    }
    action.editField('memberIds', [...next]);
    setSelected(next);
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    if (membersUnavailable || edit.blocked || action.pending || current === undefined) {
      return;
    }

    const submitted = { memberIds: [...selected] };
    await edit.save(
      submitted,
      async () =>
        (
          await api<Team>(`/teams/${team.id}/coaches`, {
            method: 'PUT',
            body: submitted,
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
      <fieldset
        ref={picker}
        tabIndex={-1}
        disabled={action.pending}
        aria-invalid={selectionError !== undefined}
        aria-describedby={selectionError === undefined ? undefined : errorId}
      >
        <legend>Choose the members who coach this team. Administrators can coach too.</legend>
        {selectionError !== undefined && (
          <p id={errorId} className="field-error">
            {selectionError}
          </p>
        )}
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
        disabled={action.pending}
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
      <div className="dialog-actions">
        <button ref={cancelRef} type="button" disabled={edit.busy} onClick={edit.cancel}>
          Cancel
        </button>
        <PendingButton
          type="submit"
          disabled={membersUnavailable}
          aria-disabled={edit.blocked}
          pending={action.pending}
          pendingLabel={edit.savePendingLabel}
          pendingAnnouncement={edit.savePendingLabel}
        >
          Save coaches
        </PendingButton>
      </div>
      <TeamSaveFeedback edit={edit} />
    </form>
  );
}
