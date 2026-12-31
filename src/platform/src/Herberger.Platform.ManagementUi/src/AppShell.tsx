import type { ReactNode } from 'react';
import { NavLink } from 'react-router';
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
  const { state, signOut, signingOut, signOutError } = useSession();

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
                onClick={() => void signOut()}
              >
                Sign out
              </PendingButton>
            </p>
          </>
        ) : null}
      </header>
      <main id="main" tabIndex={-1}>
        {signOutError === null ? null : <p role="alert">{signOutError}</p>}
        {children}
      </main>
    </>
  );
}
