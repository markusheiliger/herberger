# Contract: `src` Layout

This is the required folder set. Every path below MUST exist and contain a `README.md`, and no
other folders may exist under `src` when this feature is complete. The
[quickstart](../quickstart.md) checks this list.

```text
src/
├── README.md                               # Overview of the whole layout (FR-011)
├── shared/                                 # Cross-block contracts only (FR-008)
│   └── platform-api/                       # Owner: Platform. Consumers: Client, Staff
├── platform/                               # .NET Aspire solution
│   ├── actions/                            # CI composite actions run by build-and-test.yml
│   │   ├── prepare/
│   │   ├── build/
│   │   └── test/
│   ├── src/
│   │   ├── Herberger.Platform.AppHost/         # Local dev orchestration (Platform resources only)
│   │   ├── Herberger.Platform.ServiceDefaults/ # Shared Aspire service defaults
│   │   ├── Herberger.Platform.Api/             # REST API; serves the Management Web UI in production
│   │   ├── Herberger.Platform.ManagementUi/    # Management Web UI (React SPA)
│   │   ├── Herberger.Platform.Persistence/     # PostgreSQL access and FluentMigrator migrations
│   │   └── Herberger.Platform.Storage/         # S3-compatible object storage integration
│   ├── deploy/                             # Future Docker Compose stamp definitions
│   └── tests/
│       ├── unit/
│       ├── integration/
│       └── contract/
├── client/                                 # Electron coach workspace
│   ├── actions/                            # CI composite actions run by build-and-test.yml
│   │   ├── prepare/
│   │   ├── build/
│   │   └── test/
│   ├── apps/
│   │   └── desktop/                        # The Electron app
│   ├── packages/
│   │   ├── ui/                             # Client UI components
│   │   └── domain/                         # Client domain logic
│   └── tests/
│       ├── unit/
│       ├── integration/
│       └── contract/
└── staff/                                  # Distributed analytics
    ├── actions/                            # CI composite actions run by build-and-test.yml
    │   ├── prepare/
    │   ├── build/
    │   └── test/
    ├── manager/
    │   ├── Herberger.Staff.Manager/        # Manager app (tray and headless modes)
    │   └── Herberger.Staff.Manager.Core/   # Manager shared core library
    ├── sdk/                                # Python Staff SDK
    ├── containers/                         # One folder per analytics container
    │   ├── detector/
    │   └── render/
    └── tests/
        ├── unit/
        ├── integration/
        └── contract/
```

## README content contract

Each `README.md` MUST:

1. State the folder's purpose in one or two sentences.
2. Say what belongs here and, where confusion is likely, what does not.
3. Link to its parent README (except `src/README.md`, which links to the root README).
4. Avoid claiming that anything is implemented, supported or qualified (Principle IV).

Specific READMEs MUST also contain:

| README | Required content |
|---|---|
| `src/README.md` | The tree above; a link to each top-level folder's README; the dependency rule (blocks may depend on `src/shared`, never on each other; `src/shared` depends on nothing). |
| `src/shared/README.md` | Contracts only; `<owner>-<contract>` naming; no UI, domain or utility code. |
| `src/shared/platform-api/README.md` | Owner (Platform) and consumers (Client, Staff Manager, Staff SDK). |
| `src/platform/README.md` | The area-to-folder table; the Management Web UI is served by the Platform in production and is not a separate service. |
| `src/platform/src/Herberger.Platform.AppHost/README.md` | Orchestrates only Platform resources; never references Staff or Client. |
| `src/client/README.md` | Packaging configuration belongs to `apps/desktop`; there is no separate infrastructure folder. |
| `src/staff/README.md` | Staff runs independently in local development and reaches the Platform only through `src/shared/platform-api`. |
| `src/staff/containers/README.md` | The per-container structure and numbered steps to add a container. |
| `src/<block>/tests/README.md` | What unit, integration and contract tests cover (Principle VII). |
