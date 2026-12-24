# Herberger.Platform.Storage

Object storage integration for media and artifacts through the S3 API. RustFS is the
default S3-compatible store; using only the S3 API keeps it replaceable.

`ObjectStore` (AWSSDK.S3) creates and keeps the single bucket private, stores multipart
uploads and artifacts, and deletes media. Callers never get object-store credentials or
presigned URLs: reads go through the Platform's authenticated endpoints, which forward to a
short-lived presigned URL on the internal network only. Integration tests cover multipart
upload and resume, cleanup, and authenticated range reads against RustFS. The Compose
performance test also measures playback range reads through the Client API. Other
S3-compatible stores are untested.

Back to [Platform projects](../README.md).

**Does not belong here**: database access, which belongs in
[Herberger.Platform.Persistence](../Herberger.Platform.Persistence/README.md).
