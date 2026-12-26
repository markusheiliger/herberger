# UX conventions

The desktop Client and the Management Web UI follow one set of terms, interaction patterns and
visual conventions (constitution Principle VIII). This document is the single place those rules
are written down; `src/shared` holds contracts only. A new pattern is added here before it is
used, and only when no existing pattern fits.

## Domain terms

Use these words, with these meanings, in both user interfaces, the Platform contracts and the
documentation. Do not introduce synonyms.

| Term | Meaning |
|---|---|
| Club | The one organization a Platform stamp serves. |
| Member | A person with an account in the club. Every member can coach. |
| Administrator | A member who also has administrator access and may use the Management Web UI. |
| Coach | A member working with their assigned teams in the desktop Client. |
| Team | A group in the club that members coach. |
| Match | A fixture of a team. |
| Video | Footage uploaded for a match. It is *pending*, *accepted* or *rejected*. |
| Analysis | Processing of one accepted video: *waiting*, *detecting*, *rendering*, *completed*, *failed* or *withdrawn*. |
| Job | One unit of analysis work (detection or render) that a Staff Manager claims. |
| Artifact | A stored result of a job, such as detection results or an overlay video. |
| Staff Manager | A trusted contributor's program that claims jobs. |

Say "archive" for hiding something while keeping it, and "delete" only for permanent removal.

## Feedback

- Every action shows a pending state within 100 ms of the input, for example a disabled button
  with a busy indicator and the text "Saving…".
- Every action ends in a visible final state: a success notice or an error message.
- Work that takes longer than 1 s keeps showing progress; uploads and analyses show their stage
  or percentage until they finish.
- Notices are announced to assistive technology through a polite live region; errors use an
  assertive one.

## Error messages

Every error message has two parts:

1. **What happened**, in plain words, for example "The team name is already used by another team."
2. **What to do next**, for example "Choose a different name, or archive the other team first."

Messages never show stack traces, internal identifiers, storage locations or other members' data.
When access is denied, say that the member lacks permission and whom to contact.

## Destructive actions

- Deleting, revoking or archiving asks for confirmation in a dialog that names the item and the
  consequence, for example "Delete video *Final 2026-05-03*? Its stored files are removed and
  cannot be recovered."
- The confirming button repeats the action ("Delete video"); the safe choice ("Cancel") has focus
  when the dialog opens.

## Lists

- Lists load in pages and offer "Load more" instead of loading everything.
- An empty list says what is missing and how to add it.

## Accessibility (WCAG 2.2 Level AA)

- Every task can be completed with the keyboard alone, in a logical focus order, with a visible
  focus indicator. Sticky headers, notices and other overlays must not completely hide the
  focused control.
- A "Skip to main content" link is the first focusable element.
- Every form field has a visible label; errors are tied to their field and announced.
- Text contrast is at least 4.5:1 (3:1 for large text and interface components).
- Targets are at least 24 × 24 CSS pixels.
- Provide a single-pointer alternative to dragging and allow password managers and paste in
  sign-in and recovery forms.
- Information is never conveyed by color alone.
- Pages have one `h1` and a meaningful title.
