# Staff

The distributed analytics system. The Staff Manager runs on trusted contributors' machines,
claims work from the Platform and supervises analytics containers that do the processing. No
application code exists yet.

Back to the [source overview](../README.md).

| Folder | Contents |
|---|---|
| [manager](manager/README.md) | The Staff Manager |
| [sdk](sdk/README.md) | The Python Staff SDK used by containers |
| [containers](containers/README.md) | One folder per analytics container |
| [tests](tests/README.md) | All Staff tests |
| [actions](actions/README.md) | CI setup, build and test steps for Staff |

Staff runs independently during local development; the Platform's orchestration does not start
it. Staff reaches the Platform only through its published interfaces in
[`src/shared/platform-api`](../shared/platform-api/README.md).
