import { useEffect, useRef, useState, type ReactNode } from 'react';
import { NavLink } from 'react-router';
import { ApiError } from './api/client';
import { appName } from './components/PageTitle';
import { PendingButton } from './components/PendingButton';
import { useSession } from './session';

const sections = [
  { to: '/members', label: 'Members' },
  { to: '/teams', label: 'Teams' },
  { to: '/media', label: 'Media' },
  { to: '/analyses', label: 'Processing' },
  { to: '/staff-managers', label: 'Staff Managers' },
  { to: '/email-deliveries', label: 'Email deliveries' },
  { to: '/access-denials', label: 'Access denials' },
  { to: '/settings', label: 'Settings' },
];

/**
 * The page frame: a skip link, the administration sections, and the main area.
 */
export function AppShell({ children }: { children: ReactNode }) {
  const { state, signOut } = useSession();
  const [signingOut, setSigningOut] = useState(false);
  const [error, setError] = useState('');
  const endSession = async () => {
    setSigningOut(true);
    setError('');
    try {
      await signOut();
    } catch (caught) {
      setError(caught instanceof ApiError ? caught.message : 'Sign-out failed. Try again.');
    } finally {
      setSigningOut(false);
    }

    /** Public pages stay open after sign-out, so they need a result in place of the sign-in page. */
    export function SignOutResult() {
      const { state } = useSession();
      const signedOut = state.kind === 'signed-out' && state.explicit;
      const result = useRef<HTMLParagraphElement>(null);

      useEffect(() => {
        if (signedOut && document.activeElement === document.body) {
          result.current?.focus();
        }
      }, [signedOut]);

      return (
        <div className="notices" role="status">
          {signedOut && (
            <p ref={result} tabIndex={-1} className="notice notice-success">
              You are signed out.
            </p>
          )}
        </div>
      );
    }
  };
  return (
    <>
      <a className="skip-link" href="#main">
        Skip to main content
      </a>
      <header className="app-header">
        <p className="app-name">{appName}</p>
        {state.kind === 'signed-in' ? (
          <>
            <nav aria-label="Administration">
              <ul>
                {sections.map((section) => (
                  <li key={section.to}>
                    <NavLink to={section.to}>{section.label}</NavLink>
                  </li>
                ))}
              </ul>
            </nav>
            <p className="signed-in-as">
              Signed in as {state.me.displayName}{' '}
              <PendingButton
                type="button"
                pending={signingOut}
                pendingLabel="Signing out…"
                onClick={() => void endSession()}
              >
                Sign out
              </PendingButton>
            </p>
          </>
        ) : null}
      </header>
      <main id="main" tabIndex={-1}>
        {error && <p role="alert">{error}</p>}
        {children}
      </main>
    </>
  );
}
