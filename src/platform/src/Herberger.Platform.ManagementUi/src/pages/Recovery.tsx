import { useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router';
import { api, UnconfirmedMutation } from '../api/client';
import { useNoticeActions } from '../components/Notices';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { PasswordForm } from './PasswordForm';

/** Account recovery: request a link by email, or set a new password with the link's token. */
export function Recovery() {
  const { token } = useParams();
  return token === undefined ? <RequestRecovery /> : <ResetPassword token={token} />;
}

function RequestRecovery() {
  const action = useAction({ audience: 'public' });
  const { notify, begin } = useNoticeActions('public');
  const [email, setEmail] = useState('');
  const [emailError, setEmailError] = useState<string>();
  const [accepted, setAccepted] = useState(false);
  const form = useRef<HTMLFormElement>(null);
  const emailField = useRef<HTMLInputElement>(null);
  const signIn = useRef<HTMLAnchorElement>(null);
  const moveFocus = useRef(false);
  const unconfirmed = action.error instanceof UnconfirmedMutation;

  useLayoutEffect(() => {
    if (accepted && moveFocus.current && document.activeElement === document.body) {
      signIn.current?.focus();
    }
  }, [accepted]);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.pending) return;
    const field = emailField.current;
    if (field !== null && !field.validity.valid) {
      const correction = field.validity.valueMissing
        ? 'Enter your email address.'
        : 'Enter a valid email address, for example coach@example.org.';
      setEmailError(correction);
      notify('error', correction);
      field.focus();
      return;
    }
    void action.run(async () => {
      try {
        await api('/auth/recovery', { method: 'POST', body: { email } });
      } catch (error) {
        if (!(error instanceof UnconfirmedMutation)) throw error;
        throw new UnconfirmedMutation(
          'We couldn’t confirm your reset link request. Check your inbox before requesting another link.',
        );
      }
      moveFocus.current = form.current?.contains(document.activeElement) ?? false;
      setAccepted(true);
      return 'Reset link request accepted.';
    });
  };

  return (
    <>
      <PageTitle title="Reset your password" />
      {accepted ? (
        <p>If an active account uses this address, a password reset email is queued. The link works for 1 hour.</p>
      ) : (
        <form ref={form} onSubmit={submit} noValidate>
          <TextField
            ref={emailField}
            label="Email address"
            type="email"
            autoComplete="username"
            value={email}
            onChange={(e) => {
              setEmail(e.target.value);
              if (emailError !== undefined) {
                setEmailError(undefined);
                begin();
              }
            }}
            error={emailError}
            required
          />
          <PendingButton
            type="submit"
            pending={action.pending}
            pendingLabel="Requesting…"
            pendingAnnouncement="Requesting a password reset link…"
          >
            {unconfirmed ? 'Request another reset link' : 'Send reset link'}
          </PendingButton>
        </form>
      )}
      <p>
        <Link className="standalone-link" ref={signIn} to="/sign-in">
          Back to sign in
        </Link>
      </p>
    </>
  );
}

function ResetPassword({ token }: { token: string }) {
  return (
    <>
      <PageTitle title="Choose a new password" />
      <PasswordForm
        key={token}
        submitLabel="Change password"
        endpoint={`/auth/recovery/${encodeURIComponent(token)}`}
        successMessage="Your password is changed."
        completionDetail="You are signed out everywhere."
        unconfirmedMessage="We couldn’t confirm whether your password was changed."
        requestAnotherLink="request a new password reset link."
      />
    </>
  );
}
