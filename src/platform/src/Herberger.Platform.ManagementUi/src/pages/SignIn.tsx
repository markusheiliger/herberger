import { useState, type FormEvent } from 'react';
import { Link, Navigate, useLocation } from 'react-router';
import { api, UnconfirmedMutation } from '../api/client';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { SessionCheckUnavailable } from '../components/SessionCheckUnavailable';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';
import { useSession } from '../session';

export function SignIn() {
  const { state, refresh } = useSession();
  const location = useLocation();
  const action = useAction({ audience: 'public' });
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [requestedSession, setRequestedSession] = useState(false);
  const returnTo = (location.state as { returnTo?: string } | null)?.returnTo ?? '/members';

  const check = async () => {
    const current = await refresh();
    if (current?.kind === 'signed-out') {
      throw new UnconfirmedMutation('No signed-in session was found. Try signing in again.');
    }
    return undefined;
  };

  if (state.kind === 'loading') {
    return <p role="status">Checking session…</p>;
  }
  if (state.kind === 'signed-in' || state.kind === 'no-permission') {
    return <Navigate to={returnTo} replace state={{ focusHeading: requestedSession }} />;
  }
  if (state.kind === 'unavailable') {
    return (
      <SessionCheckUnavailable
        pending={action.pending}
        onRetry={() => {
          setRequestedSession(true);
          void action.run(check);
        }}
      />
    );
  }

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.pending) return;
    setRequestedSession(true);
    const submitted = { email, password };
    void action.run(
      async () => {
        try {
          await api('/auth/sign-in', { method: 'POST', body: submitted });
        } catch (error) {
          if (!(error instanceof UnconfirmedMutation)) throw error;
        }
        return check();
      },
      { submitted },
    );
  };

  return (
    <>
      <PageTitle title="Sign in" />
      <form onSubmit={submit} noValidate>
        <TextField
          label="Email address"
          type="email"
          autoComplete="username"
          value={email}
          onChange={(e) => {
            action.editField('email', e.target.value);
            setEmail(e.target.value);
          }}
          error={action.fieldErrors.get('email')}
          required
        />
        <TextField
          label="Password"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => {
            action.editField('password', e.target.value);
            setPassword(e.target.value);
          }}
          error={action.fieldErrors.get('password')}
          required
        />
        <PendingButton
          type="submit"
          pending={action.pending}
          pendingLabel="Signing in…"
          pendingAnnouncement="Signing in…"
        >
          Sign in
        </PendingButton>
      </form>
      <p>
        <Link className="standalone-link" to="/recovery">
          Forgot your password?
        </Link>
      </p>
    </>
  );
}
