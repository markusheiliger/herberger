# Herberger.Platform.ManagementUi

Source for the Management Web UI, the browser-based club-administration single-page app.

Back to [Platform projects](../README.md).

The UI is built for and served by [Herberger.Platform.Api](../Herberger.Platform.Api/README.md)
in production. It is not deployed as a separate service or container.

**Does not belong here**: UI code for the coach's workspace, which belongs in
[`src/client`](../../../client/README.md). UI code is never shared through `src/shared`.
