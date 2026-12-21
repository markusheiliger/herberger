# Staff tests

All automated tests for Staff, kept separate from the Manager, SDK and containers. Tests for
an analytics container go in a subfolder named after it, for example `unit/detector/`.

Back to the [Staff README](../README.md).

| Folder | Covers |
|---|---|
| [unit](unit/README.md) | Manager, SDK and container logic in isolation |
| [integration](integration/README.md) | SDK and Manager interaction against real or containerized dependencies |
| [contract](contract/README.md) | Staff's use of `src/shared/platform-api` |
