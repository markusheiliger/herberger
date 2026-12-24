import { useEffect, type ReactNode } from 'react';
import { NavLink, useLocation } from 'react-router';
import { NoticeProvider } from './components/Notices';
import { MediaDeletionProvider } from './components/MediaDeletionProgress';
import { appName } from './components/PageTitle';
import { SignOutButton } from './components/SessionFeedback';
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
  const { state } = useSession();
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
              Signed in as {state.me.displayName} <SignOutButton />
            </p>
          </>
        ) : null}
      </header>
      <main id="main" tabIndex={-1}>
        <NoticeProvider>
          {state.kind === 'signed-in' ? <MediaDeletionProvider>{children}</MediaDeletionProvider> : children}
        </NoticeProvider>
      </main>
    </>
  );
}
