# Contract: Browser Run Failure Report

Consumers: maintainers and reviewers reading a failed run, and the implementation agent
classifying a failure (research R4). Producer: `e2e/failure-reporter.ts` in the Management Web UI
browser suite.

## Where it is

- **Job log**: each failed test's failure message names the failing step and, for a sign-in, both
  step outcomes (FR-001, FR-002).
- **Downloadable result**: when a browser run has at least one failed test, the Platform block's
  test action uploads `e2e-results/failures.json` as the artifact
  `management-ui-e2e-failures-<run id>-<run attempt>-<job>`, kept for 30 days. A run without
  failures uploads nothing.

## `failures.json`

```json
{
  "version": 1,
  "run": { "startedAt": "2026-12-28T15:00:00.000Z", "commit": "<sha or null>" },
  "failures": [
    {
      "scenario": { "title": "an administrator signs in, invites, …", "file": "e2e/administration.spec.ts" },
      "failingStep": "session check",
      "category": "behavior",
      "signIn": {
        "submission": { "kind": "response", "status": 200, "elapsedMs": 412 },
        "sessionCheck": { "kind": "response", "status": 401, "elapsedMs": 455 },
        "failingStep": "session-check"
      },
      "error": "Session check after sign-in returned 401; expected 200.",
      "startedAt": "2026-12-28T15:03:12.000Z",
      "durationMs": 6120
    }
  ]
}
```

Field meanings and rules are in [data-model.md](../data-model.md). `signIn` is omitted for
tests that did not sign in through the real sign-in path. `commit` comes from `GITHUB_SHA` when
set.

## Sign-in failure messages

| Case | Message (job log and `error`) |
|------|-------------------------------|
| Submission rejected | `Sign-in submission returned <status>; expected 200.` |
| Submission without response | `Sign-in submission received no response: <reason>.` |
| No submission observed | `No sign-in submission was sent.` |
| Session check without a session | `Session check after sign-in returned <status>; expected <expected>.` |
| Session check without response | `Session check after sign-in received no response: <reason>.` |

## Guarantees

- No password, token, cookie or other header value appears in the job log or in `failures.json`
  (FR-003); request and response headers and bodies are never read.
- No browser trace, screenshot or video is produced or kept (FR-012).
- `version` changes only when a field is removed or changes meaning.
