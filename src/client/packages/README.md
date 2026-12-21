# Client packages

Libraries used by the Client's apps.

Back to the [Client README](../README.md).

| Folder | Contents |
|---|---|
| [ui](ui/README.md) | Client UI components |
| [domain](domain/README.md) | Client domain logic |

These packages are for the Client only. They never move to `src/shared`, even when the
Management Web UI needs similar code; `src/shared` holds contracts only.
