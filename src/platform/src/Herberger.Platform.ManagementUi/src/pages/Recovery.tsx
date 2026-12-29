import { useState, type FormEvent } from 'react';
import { Link, useParams } from 'react-router';
import { api } from '../api/client';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { submitPrivateAccountAction } from '../operations/reconcileMutation';
import { PasswordForm } from './PasswordForm';

/** Account recovery: request a link by email, or set a new password with the link's token. */
export function Recovery() {
  const { token } = useParams();
  return token === undefined ? <RequestRecovery /> : <ResetPassword token={token} />;
}

function RequestRecovery() {
  const action = useAction();
  const [email, setEmail] = useState('');
  const [sent, setSent] = useState(false);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    void action
      .run(async () => {
        await submitPrivateAccountAction(
          () => api('/auth/recovery', { method: 'POST', body: { email } }),
          'If an account uses this address, check its email before requesting another link.',
        );
        return 'Check your email.';
      })
      .then(setSent);
  };

  return (
    <>
      <PageTitle title="Reset your password" />
      {sent ? (
        <p>If an account uses this address, we sent it a link to reset the password. The link works for 1 hour.</p>
      ) : (
        <form onSubmit={submit} noValidate>
          <TextField
            label="Email address"
            type="email"
            autoComplete="username"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            error={action.error?.fieldError('email')}
            required
          />
          <PendingButton type="submit" pending={action.pending} pendingLabel="Sending…">
            Send reset link
          </PendingButton>
        </form>
      )}
      <p>
        <Link to="/sign-in">Back to sign in</Link>
      </p>
    </>
  );
}

function ResetPassword({ token }: { token: string }) {
  const action = useAction();
  const [done, setDone] = useState(false);

  const reset = (password: string) =>
    void action
      .run(async () => {
        await submitPrivateAccountAction(
          () => api(`/auth/recovery/${encodeURIComponent(token)}`, { method: 'POST', body: { password } }),
          'Try signing in with the new password before requesting another reset link.',
        );
        return 'Your password is changed.';
      })
      .then(setDone);

  return (
    <>
      <PageTitle title="Choose a new password" />
      {done ? (
        <p>
          Your password is changed and you are signed out everywhere. <Link to="/sign-in">Sign in</Link> with the new
          password.
        </p>
      ) : (
        <PasswordForm submitLabel="Change password" pending={action.pending} error={action.error} onSubmit={reset} />
      )}
    </>
  );
}
