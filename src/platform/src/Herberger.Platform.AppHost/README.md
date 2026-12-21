# Herberger.Platform.AppHost

The .NET Aspire host that composes the Platform for local development.

Back to [Platform projects](../README.md).

**Belongs here**: orchestration of Platform resources only: the Management Web UI, the REST
API, the database and object storage.

**Does not belong here**: references to Staff or Client folders. Staff and the Client run
independently and reach the Platform only through its published interfaces. Production
deployment definitions belong in [`deploy`](../../deploy/README.md).
