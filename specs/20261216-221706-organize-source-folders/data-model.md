# Data Model: Organize Source Folders

This feature defines a source ownership hierarchy, not persisted application data.

| Entity | Path | Responsibility | Relationships and constraints |
|---|---|---|---|
| Client | `src/client` | Desktop coach workspace | One of exactly three immediate `src` directories. |
| Platform | `src/platform` | Authority for club data, access, media, and durable workflow state; coordinates processing and serves the Management Web UI in production | One of exactly three immediate `src` directories. Management Web UI source belongs here; it is not a separate scaffold directory or production service. |
| Staff | `src/staff` | Parent grouping for staff-side components | One of exactly three immediate `src` directories; has exactly three immediate children: `manager`, `sdk`, and `containers`. |
| Staff Manager | `src/staff/manager` | Discovers and claims work from Platform and supervises Linux Staff Containers through the Docker Engine API | Child of Staff; does not perform video processing or invoke Docker CLI as a subprocess. |
| Staff SDK | `src/staff/sdk` | Shared synchronous Python SDK for Staff Containers to communicate with Platform | Child of Staff; shared by Detector and Render. |
| Staff Containers | `src/staff/containers` | Groups job-specific processing containers | Child of Staff; has distinct immediate children `detector` and `render`. |
| Detector | `src/staff/containers/detector` | Object detection processing | Child of Staff Containers; uses the shared Staff SDK. |
| Render | `src/staff/containers/render` | Overlay rendering processing | Child of Staff Containers; uses the shared Staff SDK. |

## Validation rules

- `src` has exactly three immediate directories: `client`, `platform`, and `staff`.
- `src/staff` has exactly three immediate directories: `manager`, `sdk`, and `containers`.
- `src/staff/containers` has distinct immediate directories `detector` and `render`.
- Empty required directories are tracked by placeholders so they exist after checkout.
- Ownership documentation distinguishes Manager supervision from worker processing and says Platform source contains the Management Web UI and Platform serves it in production.
- The hierarchy does not represent runnable projects, runtime contracts, access controls, initialization, deployment changes, or qualified support.
