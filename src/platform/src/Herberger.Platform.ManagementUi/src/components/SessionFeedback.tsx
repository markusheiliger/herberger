import { useState } from 'react';
import { useSession } from '../session';
import { PageTitle } from './PageTitle';
import { PendingButton } from './PendingButton';

export function SessionUnavailable() {
  const { refresh } = useSession();
  return (
    <>
      <PageTitle title="Session unavailable" />
      <p role="alert">We couldn’t check your session. Check your connection and try again.</p>
      <button type="button" onClick={() => void refresh()}>
        Try again
      </button>
    </>
  );
}

export function SignOutButton() {
  const { signOut } = useSession();
  const [status, setStatus] = useState<'idle' | 'pending' | 'failed'>('idle');
  const submit = async () => {
    setStatus('pending');
    try {
      await signOut();
    } catch {
      setStatus('failed');
    }
  };

  return (
    <>
      <PendingButton
        type="button"
        pending={status === 'pending'}
        pendingLabel="Signing out…"
        onClick={() => void submit()}
      >
        Sign out
      </PendingButton>
      {status === 'failed' ? (
        <span role="alert"> We couldn’t confirm sign-out. Check your connection and try signing out again.</span>
      ) : null}
    </>
  );
}
