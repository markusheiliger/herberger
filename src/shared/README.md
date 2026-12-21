# Shared contracts

The single home for contracts used across building blocks. This folder holds contracts only:
no UI components, domain logic, utilities or other implementation code. It depends on no
building block.

Back to the [source overview](../README.md).

Each contract has its own folder named `<owner>-<contract>`, where `<owner>` is the building
block that owns it.

| Folder | Owner | Consumers |
|---|---|---|
| [platform-api](platform-api/README.md) | Platform | Client, Staff Manager, Staff SDK |
