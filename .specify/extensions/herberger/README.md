# Herberger Spec Kit extension

From an initialized Spec Kit project, install this directory with
`specify extension add --dev "<absolute path to extensions/herberger>"`.
Requires Spec Kit 1.4.8 or later, Python 3, and the `gh` CLI for dispatch and issue-based specs.

The `speckit.herberger.issue` command runs automatically before Specify, ahead of the timestamp
hook. When the whole input is one issue reference (`/speckit-specify #123`, `owner/repo#123` or
an issue URL), it reads the issue with `gh` and uses its `## Spec input` section as the feature
description, after a `Source issue: <url>` line; any other input is left alone. Tracking issues
that a stopped GitHub implementation suggests carry that section (problem, evidence,
requirements, constraints, scope, success criteria, decisions already made and open questions
with recommended answers), so the new spec needs no long clarification round. An issue without
the section is used whole. The dependencies hook then records the issue in the spec's
`**Source issues**: #123` field, and Spec Kit sync closes it as a duplicate of the spec's own
issue: the spec issue replaces it.

The `speckit.herberger.timestamp` command runs automatically before Specify.
It uses UTC for timestamp-numbered spec directories and leaves explicit paths
and sequential numbering alone. Specify still creates the directory and files.

The `speckit.herberger.remediate` command runs automatically after Analyze.
It fixes the report's CRITICAL and HIGH findings, either all at once (the
default) or one by one with an approval for each. In one-by-one mode, each
finding is explained on its own (the problem with quoted text, why it matters,
the exact edit and what skipping it leaves), because the report is usually
out of view by then. It edits only the analyzed
feature's documents, leaves MEDIUM and LOW findings alone, and ends with the
next Spec Kit command to run in a copyable code block: Plan, Tasks or Converge
when its edits left documents stale, otherwise Analyze to confirm the fixes.
Run `/speckit-herberger-remediate mode=each I1 C1` to choose the mode or
limit it to specific findings.

## Spec dependencies, readiness and completion

Every `spec.md` declares its dependencies in exactly one `## Dependencies`
section, either `None` or one line per spec:

```markdown
## Dependencies

- [Herberger Platform](../20261221-210832-herberger-platform/spec.md): Client API operations and readiness contract
```

A spec that replaces another uses an optional `## Supersedes` section with the
same link format (the reason is optional). Free-form subsections such as
`### Carried-forward decisions` may follow the entries. `**Status**` is one of
`Draft`, `Ready` or `Implemented`. An optional `**Source issues**:` header field
lists the GitHub issues the spec replaces (`#9, #12` or `None`); it is required
when the spec's input starts with `Source issue: <url>`.

`scripts/specs.py` is the single parser for these rules, shared by the hooks
below and the Spec Kit sync workflow. Run
`python extensions/herberger/scripts/specs.py check` to validate every spec.
It rejects malformed or missing sections, unknown or self references, loops,
dependencies on superseded specs, superseding an implemented spec, and any
reference to another spec in a spec's folder that is not declared.

| Hook | Command | Behavior |
|---|---|---|
| Before Specify | `speckit.herberger.issue`, then `speckit.herberger.timestamp` | Resolves `/speckit-specify #<issue>` to the issue's `## Spec input`; then uses a UTC timestamp prefix for the new spec directory. |
| After Specify, Clarify, Plan | `speckit.herberger.dependencies` | Adds or updates `## Dependencies`, and `**Source issues**` for a spec started from an issue. |
| Before Implement (first) | `speckit.herberger.readiness` | Checks artifacts and declared dependencies, then runs the Analyze passes: CRITICAL and HIGH findings, and MEDIUM findings that leave a decision open, block implementation with a recommended `/speckit-herberger-remediate` or `/speckit-clarify` prompt. It then sets `**Status**: Ready` whenever the spec is not Ready, and commits and pushes the spec folder with the user's approval; declining blocks implementation, because implementation needs the pushed spec. It blocks `github` mode for specs whose tasks change `.github/workflows/`. Inside GitHub Actions it is skipped: the workflows start implementation only for a Ready, published spec and own the branch. |
| Before Implement (second) | `speckit.herberger.dispatch` | Asks whether to implement locally (default) or on GitHub, unless `/speckit-implement local` or `/speckit-implement github` says so; unattended runs use local. Local sets `speckit:implement:local` on the spec's issue and warns if GitHub is already implementing it. GitHub sets `speckit:implement:github` instead and stops; orchestrate takes over. Inside GitHub Actions it changes nothing and lets the implementation continue. |
| After Implement, after Converge | `speckit.herberger.complete` | Runs Converge once every task is done; sets `Implemented` when it converges, or back to `Ready` when it appends tasks. Inside GitHub Actions it only reports, because the implement workflow runs Converge and sets the status. |

## GitHub workflows

Scripts live in a folder named after their workflow; `.github/workflows/_shared/` holds the GitHub
client and the `tasks.md` helpers they share. Every script is standard-library Python with tests
next to it (`python -m unittest discover -s .github/workflows/<folder>`).

| Workflow | Trigger | What it does |
|---|---|---|
| Spec Kit sync | Push to `main` | Mirrors each spec to an issue labeled `speckit:spec` and one `speckit:status:*` label, mirrors `## Dependencies` as Blocked by links, closes each open issue in `**Source issues**` as a duplicate of the spec's issue (never reopens one), and assigns everyone who committed to the spec folder (never removes assignees). Keeps `implementing` and `failed`, which belong to the workflows below. |
| Spec Kit issues | Issue labeled or closed | The only workflow listening to issue events. Keeps one value per `speckit:<group>:` group, for example `speckit:implement:local` or `github`. Starts orchestrate when an issue gets `speckit:implement:github`, so the implementation starts right away, and when an issue is closed, which may unblock specs waiting for it. |
| Spec Kit orchestrate | Every 5 minutes, when Spec Kit issues starts it, and when a spec pull request closes | Starts up to `SPECKIT_MAX_IN_FLIGHT` (5) specs that are `speckit:implement:github`, `ready` and unblocked: sets `implementing`, creates branch `specs/<spec-id>`, opens a draft pull request that closes the issue, and dispatches implement. Closing an implementation pull request without merging cancels it: the issue (`implementing` or `failed`) goes back to `ready` without `speckit:implement:github`, its implement runs are cancelled and its branch is deleted, so a restart begins from scratch. |
| Spec Kit implement | Dispatch | Each run first merges the default branch into the spec branch so the pull request stays mergeable: it pushes a clean merge itself, lets the agent resolve conflicts in one merge commit (prompt `prompt-merge.md`; publish refuses leftover conflict markers), and, when the default branch changed `.github/workflows/`, pushes the merge with a GitHub App token, because `GITHUB_TOKEN` cannot push workflow files. Set the repository variable `SPECKIT_APP_ID` and secret `SPECKIT_APP_PRIVATE_KEY` of an app installed on the repository with Contents and Workflows read and write; only merge pushes use it. Without the app, or when its token cannot be created, the run falls back to `GITHUB_TOKEN` and such a merge stops with `speckit:status:failed`, the reason and the commands for a manual merge. It only works on a draft pull request and skips one that is ready for review. Then one step per run, then dispatches itself, each on its own branch of the run after `decide`: `implement` for the first phase with open tasks, `converge` until a round appends no tasks, even when it only updated `learnings.md` or `ledger.md` (a spec with open tasks, or whose tasks the previous run implemented, is never converged), `merge` for merge conflicts, then `test`, which runs Build and test for the blocks the spec branch changed since it left the default branch, at the commit `decide` resolved. When it passes and the branch is still at that commit, the next run's `review` step opens one review thread per unanswered open spec decision in `learnings.md` and per `needs human verification` item in `ledger.md`, on its heading or row, each with the command converge recommended ready to paste, and lists them in one comment. While any is left, the pull request stays a draft with the `speckit:handoff` label and Spec Kit review starts the code review once they are all settled; otherwise the step sets `Implemented`, marks the pull request ready and requests a review from Copilot only. When the branch moved, it tests again. When it fails, `analyze` reads the failed block jobs' logs: failures the code causes become concrete tasks in one new `Phase N: Test fixes` phase of `tasks.md` (up to 3 rounds), which the next run implements and converge checks again before the next test; failures only the environment causes (runner, network, package feeds) start a proof run that tests the same commit again (up to 2 in a row). Otherwise it sets `speckit:status:failed`. A stop stays a green run but emits an `Implementation stopped` warning annotation, and the run summary's first line links the stop comment. The agent branches call Spec Kit implement agent. The pull request is the implementation log: each task is one commit, and each attempt at a phase gets one comment that links to the phase's heading in `tasks.md`, posted when it starts so the phase's commits appear underneath, then updated with the agent's summary when the phase is done (or partly done, when the next run continues it) or the reason when it stops. A retried phase gets a new comment. |
| Spec Kit implement agent | Called by implement | Runs Copilot CLI on the spec branch for one agent branch of implement, one session per prompt in `speckit-implement-agent/` (`prompt-implement.md`, `prompt-converge.md`, `prompt-fix.md`, `prompt-merge.md`, `prompt-analyze.md`, each with the shared `prompt-rules.md`): `/speckit-implement` processes every open task in the first incomplete phase, one commit per task, then runs the phase's tests; `/speckit-converge` checks for gaps. Both run every mandatory extension hook. When the phase's tests fail, up to 2 fix sessions follow, each with a fresh context that gets only the failing commands and the commits; the job summary lists the test files they changed. A phase that still fails is not published. The analysis gets the failed test jobs' logs, follows the constitution and converge's append contract (APPEND-ONLY, NEVER REWRITE: one new `Phase N: Test fixes` section at the end of `tasks.md`), and publish refuses any other change. Implementation commits change nothing under `specs/` but checkboxes of the spec's `tasks.md`: spec artifacts are its input, so a task asking for a design document change is done without it and the commit body leaves the change to review; only tasks of a `Review fixes` phase, which a reviewer requested, may correct the spec's documents. Converge commits may likewise only append to `tasks.md` and keep the spec's `learnings.md` and `ledger.md` (presets `learnings` and `ledger` under `presets/`): a round that appends no tasks but changes either file commits it alone and reports `committed`. It installs the `specify` release recorded in `.specify/integration.json` and stops when an installed extension differs from its source under `extensions/`. Its agent job has no write token and reports `committed`, `failing`, `noop`, `converged` or `environment` in a result file per session; its publish job checks its commits (a `Spec: <spec-id>` trailer, nothing under `.github/workflows/`) and pushes them, also when a later step of the agent job failed after the agent committed. The agent job runs each block's `prepare` action from a separate sparse checkout of the spec branch (`actions-source/`), because the runner re-reads a local composite action for its post steps and a task may change its steps; the agent's commits must not touch `actions-source/` or `workflow-source/`. Each commit's first line names its task, for example `T143 Extend live Management responses`, so the pull request shows what was implemented; fix commits start with `Fix:`, converge commits with `Converge:` and analysis commits with `Test fixes:`. The agent job has a 360-minute timeout. Optionally, set the repository variable `SPECKIT_AGENT_MAX_CREDITS` to cap Copilot AI credits per session; `SPECKIT_AGENT_MODEL` overrides the model (default `auto`). |
| Spec Kit commands | Pull request comments | `/retry [note]` in the conversation resumes a `failed` spec and turns its pull request back into a draft. The optional note is your decision for the stopped work, which every agent session follows until the next task phase is done; a stop comment recommends one ready-to-paste `/retry` with the note the agent suggests. When that note tracks deferred work in an issue (`#<issue>`), the comment recommends `/issue <title>` with the agent's tracking issue body on the lines below, then a blank line and the `/retry`: `/issue` creates exactly that issue (posting the same title and body again reuses the open issue) and `/retry` uses its number in place of `#<issue>`. The issue's `## Spec input` section is complete input for `/speckit-specify #<number>`. Each comment line starting with `/issue` or `/retry` begins a command; the lines below it, blank lines and indentation included, belong to its argument. The tracking issue mentions the spec's issue and pull request but uses no closing keywords, sub-issue link or `speckit:` labels. Write access required. |
| Spec Kit review | Review submitted on a spec pull request that is ready for review, or on a draft with the `speckit:handoff` label | On a `speckit:handoff` draft, whose "Decisions before code review" comment mentions the issue's assignees, the reviewer first settles the open spec decisions and human checks through their item threads (below; submit a **Comment** review); once none is left, it sets `Implemented`, removes the label, marks the pull request ready and requests Copilot, and a `/task` instead removes the label and continues implementation. Then Copilot reviews first; its review requests the issue's assignees. They resolve the review threads they decline, with a reply saying why, then submit **Request changes** (write access required): every unresolved review thread, Copilot's included, and the review's own text become tasks in one new `Phase N: Review fixes` phase of `tasks.md`. Each thread gets a reply naming its task and is resolved, the spec goes back to `Ready` when it was `Implemented`, the pull request becomes a draft and implement continues; Copilot reviews again once it is done. **Approve** declines the remaining findings. In the item threads of open spec decisions and human checks, a command in a reply says how the item is settled and resolving the thread says it is done; any submitted review applies every resolved thread with a command in one commit: `/answer <text>` records a decision's `- **Answer**: …` in `learnings.md`, `/issue <title>` with a body creates a follow-up spec issue and records it as the answer, `/confirm <evidence>` and `/defer <reason>` set a check's ledger row to `confirmed by reviewer` or `deferred by reviewer`, and `/task <change>` adds a Review fixes task. A resolved thread without a valid command is reopened, and a command in an unresolved thread waits. No command edits `spec.md`, the plan artifacts or an existing task, so none makes the spec stale. Reviews of any other draft are ignored. A Copilot review never approves; merge once an assignee approved. |
| Spec Kit learn | Push to `main` that adds or changes a `specs/*/learnings.md`, or manual (optionally `full`) | Compiles the specs' `learnings.md` files, which `/speckit-converge` keeps, into `.specify/memory/learnings.md` next to the constitution: if-then guidance without spec references in `## Clarify`, `## Plan`, `## Tasks` and `## Analyze` sections, which the `learnings` preset makes those commands apply so specs are complete before implementation and need fewer converge rounds. One Copilot CLI session (prompt `prompt-learn.md`) without a write token folds the new learnings into the file; the run fails when it changed any other file or the guidance names a spec, task, requirement or phase. The publish job checks the file again and pushes it straight to `main` with `GITHUB_TOKEN`. Only one run at a time and none is cancelled; the file records the commit it was compiled through (`<!-- learned-through: <sha> -->`) and each run compiles every spec learnings change since then up to the latest `main`, so a run that concurrency replaced, or that failed, is caught up by the next one. |
| Build and test | Push to `main` that changes `src/`, manual dispatch, called by implement | One job per building block (folder under `src/`) that runs the block's composite actions `src/<block>/actions/prepare`, `build` and `test`; input `blocks` is `?` (changed), `*` (all) or a list. The agent runs every block's `prepare` action for its own setup. A manual run on a branch with an open pull request deploys that pull request's preview. |

Spec Kit sync run titles show the trigger: `Spec Kit sync - Push to main` or
`Spec Kit sync - Manual run`.

GitHub sets the Build and Test run title before the workflow selects blocks, so it shows the
selection mode. Open the run's **Summary** for the resolved list in alphabetical order, for example
`Build and Test - client | platform | staff`.

Setup: enable *Settings → Actions → General → Allow GitHub Actions to create and approve pull
requests*, and add the `COPILOT_GITHUB_TOKEN` secret for the agent.

`GITHUB_TOKEN` cannot push files under `.github/workflows/`, so a block's build lives in its
composite actions instead. A spec with open tasks that name `.github/workflows/` is local-only:
`specs.py` reports them as `workflow_tasks`, readiness blocks `/speckit-implement github`, and
sync removes `speckit:implement:github` from its issue.

Once installed, edits under `extensions/herberger` are reinstalled
automatically: the Copilot `sessionStart` hook in `.github/hooks/` compares
the source with `.specify/extensions/herberger` and runs
`specify extension add --dev --force` when they differ.

Run the tests with `python -m unittest discover -s extensions/herberger/tests`.
`.extensionignore` keeps them out of installed copies.

The [MIT-licensed upstream command and helper](https://github.com/markusheiliger/speckit-factory/tree/4483c0b3558c90640348c0c55f100d09f136d78e/src/factory)
are bundled so installation does not require the Factory checkout.
