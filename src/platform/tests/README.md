# Platform tests

The Platform's automated tests, kept separate from the projects in [`../src`](../src/README.md).
The Management Web UI's tests are the exception; see below.

Back to the [Platform README](../README.md).

| Folder | Covers |
|---|---|
| [unit](unit/README.md) | Domain logic in isolation |
| [integration](integration/README.md) | PostgreSQL, migrations and object storage against real or containerized dependencies |
| [contract](contract/README.md) | The Platform's published interfaces in `src/shared/platform-api` |

The Management Web UI keeps its tests next to its code, as Vite projects do: Vitest component
tests in `src/**/*.test.tsx` and the Playwright suite in `e2e/` of
[Herberger.Platform.ManagementUi](../src/Herberger.Platform.ManagementUi/README.md).
