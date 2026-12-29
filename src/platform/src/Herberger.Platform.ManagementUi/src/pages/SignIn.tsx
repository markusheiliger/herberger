import { useState, type FormEvent } from 'react';
import { Link, Navigate, useLocation, useNavigate } from 'react-router';
import { api, ApiError } from '../api/client';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { isAmbiguous } from '../operations/reconcileMutation';
import { useSession } from '../session';

export function SignIn() {
  const { state, refresh } = useSession();
  const navigate = useNavigate();
  const location = useLocation();
  const action = useAction();
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const returnTo = (location.state as { returnTo?: string } | null)?.returnTo ?? '/members';

  if (state.kind === 'signed-in') {
    return <Navigate to={returnTo} replace />;
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const signedIn = await action.run(async () => {
      try {
        await api('/auth/sign-in', { method: 'POST', body: { email, password } });
      } catch (error) {
        if (!isAmbiguous(error)) {
          throw error;
        }
      }
      const session = await refresh();
      if (session.kind !== 'signed-in' && session.kind !== 'no-permission') {
        throw new ApiError({
          type: 'about:blank',
          status: 0,
          title: 'Sign-in could not be confirmed.',
          detail:
            session.kind === 'signed-out'
              ? 'No signed-in session was found. Check the email address and password before trying again.'
              : 'Sign-in could not be confirmed because the session could not be checked. Reload to check your session.',
        });
      }
      return undefined;
    });
    if (signedIn) {
      void navigate(returnTo, { replace: true });
    }
  };

  return (
    <>
      <PageTitle title="Sign in" />
      <form onSubmit={(event) => void submit(event)} noValidate>
        <TextField
          label="Email address"
          type="email"
          autoComplete="username"
          value={email}
          onChange={(e) => setEmail(e.target.value)}
          error={action.error?.fieldError('email')}
          required
        />
        <TextField
          label="Password"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          error={action.error?.fieldError('password')}
          required
        />
        <PendingButton type="submit" pending={action.pending} pendingLabel="Signing in…">
          Sign in
        </PendingButton>
      </form>
      <p>
        <Link to="/recovery">Forgot your password?</Link>
      </p>
    </>
  );
}
