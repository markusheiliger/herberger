# Client

The coach's workspace: an Electron desktop app for match preparation, video and analysis
review, and team presentation. No application code exists yet.

Back to the [source overview](../README.md).

| Folder | Contents |
|---|---|
| [apps](apps/README.md) | The deployable desktop app |
| [packages](packages/README.md) | Client-only UI and domain libraries |
| [tests](tests/README.md) | All Client tests |
| [actions](actions/README.md) | CI setup, build and test steps for the Client |

Electron packaging and signing configuration belongs to [`apps/desktop`](apps/desktop/README.md).
The Client has no separate infrastructure folder; `actions` holds only its CI steps.

The Client does not own authoritative club data. It reaches the Platform only through
[`src/shared/platform-api`](../shared/platform-api/README.md).
