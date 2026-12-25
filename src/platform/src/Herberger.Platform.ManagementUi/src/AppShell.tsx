import { useEffect, type ReactNode } from 'react';
import { NavLink, useLocation } from 'react-router';
import { appName } from './components/PageTitle';
import { PendingButton } from './components/PendingButton';
import { useAction } from './components/useAction';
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
 * The page frame: a skip link as the first focusable element, the administration sections, and the main area.
 * After navigation, focus moves to the new page's heading so screen-reader and keyboard users start there.
 */
export function AppShell({ children }: { children: ReactNode }) {
  const { state, signOut } = useSession();
  const signOutAction = useAction();
  const location = useLocation();

  useEffect(() => {
    document.getElementById('page-title')?.focus();
  }, [location.pathname]);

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
                pending={signOutAction.pending}
                pendingLabel="Signing out…"
                onClick={() =>
                  void signOutAction.run(async () => {
                    await signOut();
                    return 'You are signed out.';
                  })
                }
              >
                Sign out
              </PendingButton>
            </p>
          </>
        ) : null}
      </header>
      <main id="main" tabIndex={-1}>
        {children}
      </main>
    </>
  );
}
