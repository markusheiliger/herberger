# Herberger.Platform.Email

The email outbox, its MailKit dispatcher and the Fluid (Liquid) templates.

**Belongs here**: queueing email in the caller's transaction, sending it through the
operator-configured SMTP relay with automatic retries, and rendering the HTML and text
templates.

**Does not belong here**: deciding who receives a notification (Domain) or the SQL of the
outbox tables (Persistence).

Back to [Platform projects](../README.md).
