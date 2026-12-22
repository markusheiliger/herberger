# Source

All Herberger source code lives here, grouped by building block. The tree below shows the
folders this layout defines. Blocks add their own projects inside them, such as the Platform's
Domain, Processing and Email projects, and each block's README lists its full contents.

Back to the [repository README](../README.md).

## Layout

```text
src/
├── README.md                               # This overview
├── shared/                                 # Cross-block contracts only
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

## Building blocks

- [shared](shared/README.md): contracts used across building blocks, and nothing else.
- [platform](platform/README.md): the authority for club data, access, media and workflow
  state, including the REST API and the Management Web UI it serves.
- [client](client/README.md): the coach's Electron workspace.
- [staff](staff/README.md): the distributed analytics system, made up of the Staff Manager,
  the Staff SDK and the analytics containers.

## Dependency rules

- A building block may depend on `src/shared`, but never on another building block's
  folders.
- `src/shared` depends on no building block.
- The Platform's local development orchestration covers only Platform resources. Staff and
  the Client run independently and reach the Platform only through
  [`shared/platform-api`](shared/platform-api/README.md).
