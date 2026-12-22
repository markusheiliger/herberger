# Herberger.Platform.Domain

Entities, state machines and rules of the Platform, with no infrastructure dependencies.

**Belongs here**: members and administrator access, teams, matches, videos, analyses, jobs and
attempts with their state transitions; the access rules of the data model; the notification
rules that choose email recipients.

**Does not belong here**: SQL, HTTP, object storage, email sending or Workflow Core code. Those
live in Persistence, Api, Storage, Email and Processing, which depend on this project; this
project depends on nothing.

Back to [Platform projects](../README.md).
