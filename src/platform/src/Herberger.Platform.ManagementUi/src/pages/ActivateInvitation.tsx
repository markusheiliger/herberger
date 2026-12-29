import { useState } from 'react';
import { Link, useParams } from 'react-router';
import { api } from '../api/client';
import { PageTitle } from '../components/PageTitle';
import { useAction } from '../components/useAction';
import { submitPrivateAccountAction } from '../operations/reconcileMutation';
import { PasswordForm } from './PasswordForm';

export function ActivateInvitation() {
  const { token = '' } = useParams();
  const action = useAction();
  const [done, setDone] = useState(false);

  const activate = (password: string) =>
    void action
      .run(async () => {
        await submitPrivateAccountAction(
          () => api(`/auth/invitations/${encodeURIComponent(token)}/activate`, { method: 'POST', body: { password } }),
          'Try signing in with the new password. If that does not work, ask a club administrator for a new invitation.',
        );
        return 'Your account is active.';
      })
      .then(setDone);

  return (
    <>
      <PageTitle title="Activate your account" />
      {done ? (
        <p>
          Your account is active. <Link to="/sign-in">Sign in</Link> with your email address and the new password.
        </p>
      ) : (
        <>
          <p>Choose a password to accept the invitation.</p>
          <PasswordForm
            submitLabel="Activate account"
            pending={action.pending}
            error={action.error}
            onSubmit={activate}
          />
        </>
      )}
    </>
  );
}
