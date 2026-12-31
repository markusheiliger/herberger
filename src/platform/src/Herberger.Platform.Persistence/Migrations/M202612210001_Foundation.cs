using FluentMigrator;

namespace Herberger.Platform.Persistence.Migrations;

/// <summary>Club, members, member tokens, the email outbox, the access-denial audit and Data Protection keys.</summary>
[Migration(202612210001, "Foundation")]
public sealed class M202612210001_Foundation : Migration
{
    public override void Up() => Execute.Sql("""
        CREATE EXTENSION IF NOT EXISTS citext;
        CREATE SCHEMA IF NOT EXISTS app;

        CREATE TABLE app.club (
            id uuid PRIMARY KEY,
            name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 120),
            created_at timestamptz NOT NULL
        );
        CREATE UNIQUE INDEX ux_club_singleton ON app.club ((true));

        CREATE TABLE app.member (
            id uuid PRIMARY KEY,
            email citext NOT NULL UNIQUE,
            display_name text NOT NULL CHECK (char_length(display_name) BETWEEN 1 AND 120),
            is_administrator boolean NOT NULL DEFAULT false,
            status text NOT NULL CHECK (status IN ('invited', 'active', 'revoked')),
            password_hash text NULL,
            security_stamp text NOT NULL,
            notification_emails_enabled boolean NOT NULL DEFAULT true,
            access_failed_count integer NOT NULL DEFAULT 0,
            lockout_end timestamptz NULL,
            invited_by uuid NULL REFERENCES app.member (id),
            invited_at timestamptz NOT NULL,
            activated_at timestamptz NULL,
            revoked_at timestamptz NULL,
            version integer NOT NULL DEFAULT 1
        );
        CREATE INDEX ix_member_list ON app.member (invited_at, id);

        CREATE TABLE app.member_token (
            id uuid PRIMARY KEY,
            member_id uuid NOT NULL REFERENCES app.member (id),
            purpose text NOT NULL CHECK (purpose IN ('invitation', 'recovery')),
            token_hash bytea NOT NULL UNIQUE,
            expires_at timestamptz NOT NULL,
            used_at timestamptz NULL
        );
        CREATE INDEX ix_member_token_member ON app.member_token (member_id);

        CREATE TABLE app.email_delivery (
            id uuid PRIMARY KEY,
            template text NOT NULL CHECK (template IN
                ('invitation', 'recovery', 'analysis-completed', 'analysis-failed', 'job-failed', 'manager-revoked')),
            recipient citext NOT NULL,
            model jsonb NOT NULL,
            status text NOT NULL CHECK (status IN ('queued', 'sending', 'sent', 'failed')),
            attempt_count integer NOT NULL DEFAULT 0 CHECK (attempt_count BETWEEN 0 AND 3),
            next_attempt_at timestamptz NULL,
            sending_until timestamptz NULL,
            last_error text NULL,
            created_at timestamptz NOT NULL,
            sent_at timestamptz NULL
        );
        CREATE INDEX ix_email_delivery_due ON app.email_delivery (next_attempt_at) WHERE status = 'queued';
        CREATE INDEX ix_email_delivery_sending ON app.email_delivery (sending_until) WHERE status = 'sending';
        CREATE INDEX ix_email_delivery_list ON app.email_delivery (created_at, id);

        CREATE TABLE app.email_retry_receipt (
            email_delivery_id uuid NOT NULL REFERENCES app.email_delivery (id),
            operation_id uuid NOT NULL,
            status text NOT NULL CHECK (status IN ('queued', 'sent', 'failed')),
            created_at timestamptz NOT NULL,
            PRIMARY KEY (email_delivery_id, operation_id)
        );

        CREATE TABLE app.access_denial (
            id uuid PRIMARY KEY,
            occurred_at timestamptz NOT NULL,
            caller_kind text NOT NULL CHECK (caller_kind IN ('anonymous', 'member', 'manager', 'job')),
            caller_id uuid NULL,
            operation text NOT NULL,
            reason text NOT NULL CHECK (reason IN ('unauthenticated', 'revoked', 'forbidden', 'out-of-scope', 'expired'))
        );
        CREATE INDEX ix_access_denial_occurred ON app.access_denial (occurred_at, id);

        CREATE TABLE app.data_protection_key (
            id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
            friendly_name text NULL,
            xml text NOT NULL
        );
        """);

    public override void Down() => Execute.Sql("""
        DROP TABLE app.data_protection_key;
        DROP TABLE app.access_denial;
        DROP TABLE app.email_retry_receipt;
        DROP TABLE app.email_delivery;
        DROP TABLE app.member_token;
        DROP TABLE app.member;
        DROP TABLE app.club;
        """);
}
