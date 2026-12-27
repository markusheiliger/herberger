import { Component, useEffect, useRef, type ReactNode } from 'react';
import { NavLink, useLocation, useNavigationType } from 'react-router';
import { appName } from './components/PageTitle';
import { SignOutButton } from './components/SignOutButton';
import { useSession, type SessionState } from './session';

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

interface SessionFocusProps {
  pathname: string;
  view: SessionState['kind'];
  children: ReactNode;
}

class SessionFocus extends Component<SessionFocusProps> {
  getSnapshotBeforeUpdate(previous: SessionFocusProps) {
    const { pathname, view } = this.props;
    if (
      pathname === previous.pathname &&
      view !== previous.view &&
      (view === 'unavailable' || previous.view === 'unavailable')
    ) {
      return document.activeElement;
    }
    return null;
  }

  componentDidUpdate(_previous: SessionFocusProps, _state: unknown, focused: Element | null) {
    if (focused !== null && !focused.isConnected && document.activeElement === document.body) {
      document.getElementById('page-title')?.focus();
    }
  }

  render() {
    return this.props.children;
  }
}

/**
 * The page frame: a skip link as the first focusable element, the administration sections, and the main area.
 * After navigation, focus moves to the new page's heading so screen-reader and keyboard users start there.
 */
export function AppShell({ children }: { children: ReactNode }) {
  const { state } = useSession();
  const { pathname, key, state: navigationState } = useLocation();
  const navigationType = useNavigationType();
  const previousKey = useRef(key);
  const previousPathname = useRef(pathname);
  const entryChain = useRef(true);

  useEffect(() => {
    if (previousKey.current === key) return;
    previousKey.current = key;
    const changedPage = previousPathname.current !== pathname;
    previousPathname.current = pathname;
    // Route guards replace history during document entry. User-triggered session transitions opt out.
    if (navigationType !== 'REPLACE' || navigationState?.focusHeading === true) entryChain.current = false;
    if (!entryChain.current && changedPage) document.getElementById('page-title')?.focus();
  }, [key, navigationState, navigationType, pathname]);

  return (
    <SessionFocus pathname={pathname} view={state.kind}>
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
        {children}
      </main>
    </SessionFocus>
  );
}
