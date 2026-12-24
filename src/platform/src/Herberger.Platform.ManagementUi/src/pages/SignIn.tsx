import { useState, type FormEvent } from 'react';
import { Link, Navigate, useLocation, useNavigate } from 'react-router';
import { api } from '../api/client';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { SessionUnavailable } from '../components/SessionFeedback';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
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

  if (state.kind === 'loading') {
    return <p aria-live="polite">Loading…</p>;
  }

  if (state.kind === 'unavailable') {
    return <SessionUnavailable />;
  }

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const signedIn = await action.run(async () => {
      await api('/auth/sign-in', { method: 'POST', body: { email, password } });
      return undefined;
    });
    if (signedIn) {
      await refresh();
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
          required
        />
        <TextField
          label="Password"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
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
