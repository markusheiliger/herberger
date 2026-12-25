import { useEffect, type ReactNode } from 'react';
import { Navigate, Route, Routes, useLocation } from 'react-router';
import { useNotify } from './components/Notices';
import { PageTitle } from './components/PageTitle';
import { PendingButton } from './components/PendingButton';
import { useAction } from './components/useAction';
import { AccessDenials } from './pages/AccessDenials';
import { Analyses } from './pages/Analyses';
import { ActivateInvitation } from './pages/ActivateInvitation';
import { EmailDeliveries } from './pages/EmailDeliveries';
import { Media } from './pages/Media';
import { Members } from './pages/Members';
import { NoPermission } from './pages/NoPermission';
import { Recovery } from './pages/Recovery';
import { Settings } from './pages/Settings';
import { SignIn } from './pages/SignIn';
import { StaffManagers } from './pages/StaffManagers';
import { Teams } from './pages/Teams';
import { useSession } from './session';

/**
 * Administration only: there are no screens for match preparation, video review or presentation; coaches use
 * the desktop Client (FR-013).
 */
export function AppRoutes() {
  const { state, acknowledgeSignOut } = useSession();
  const { pathname } = useLocation();
  const notify = useNotify();
  const signedOut = state.kind === 'signed-out' && state.confirmed === true;

  useEffect(() => {
    if (signedOut && pathname === '/sign-in') {
      notify('success', 'You are signed out.');
      acknowledgeSignOut();
    }
  }, [signedOut, pathname, notify, acknowledgeSignOut]);

  if (signedOut && pathname !== '/sign-in') {
    return <Navigate to="/sign-in" replace state={{ returnTo: pathname }} />;
  }

  return (
    <Routes>
      <Route path="/sign-in" element={<SignIn />} />
      <Route path="/invitations/:token" element={<ActivateInvitation />} />
      <Route path="/recovery" element={<Recovery />} />
      <Route path="/recovery/:token" element={<Recovery />} />
      <Route path="/" element={<Navigate to="/members" replace />} />
      <Route
        path="/members"
        element={
          <RequireAdministrator>
            <Members />
          </RequireAdministrator>
        }
      />
      <Route
        path="/teams"
        element={
          <RequireAdministrator>
            <Teams />
          </RequireAdministrator>
        }
      />
      <Route
        path="/media"
        element={
          <RequireAdministrator>
            <Media />
          </RequireAdministrator>
        }
      />
      <Route
        path="/analyses"
        element={
          <RequireAdministrator>
            <Analyses />
          </RequireAdministrator>
        }
      />
      <Route
        path="/staff-managers"
        element={
          <RequireAdministrator>
            <StaffManagers />
          </RequireAdministrator>
        }
      />
      <Route
        path="/email-deliveries"
        element={
          <RequireAdministrator>
            <EmailDeliveries />
          </RequireAdministrator>
        }
      />
      <Route
        path="/access-denials"
        element={
          <RequireAdministrator>
            <AccessDenials />
          </RequireAdministrator>
        }
      />
      <Route
        path="/settings"
        element={
          <RequireAdministrator>
            <Settings />
          </RequireAdministrator>
        }
      />
      <Route path="*" element={<NotFound />} />
    </Routes>
  );
}

function RequireAdministrator({ children }: { children: ReactNode }) {
  const { state } = useSession();
  const location = useLocation();
  switch (state.kind) {
    case 'loading':
      return <p aria-live="polite">Loading…</p>;
    case 'signed-out':
      return <Navigate to="/sign-in" replace state={{ returnTo: location.pathname }} />;
    case 'unavailable':
      return <SessionUnavailable />;
    case 'no-permission':
      return <NoPermission contact={state.contact} />;
    default:
      return children;
  }
}

function SessionUnavailable() {
  const { refresh } = useSession();
  const retry = useAction();
  return (
    <>
      <PageTitle title="Session unavailable" />
      <p role="alert">We couldn’t check your session. Check your connection and try again.</p>
      <PendingButton
        type="button"
        pending={retry.pending}
        pendingLabel="Checking session…"
        onClick={() =>
          void retry.run(async () => {
            await refresh();
            return undefined;
          })
        }
      >
        Try again
      </PendingButton>
    </>
  );
}

function NotFound() {
  return (
    <>
      <PageTitle title="Page not found" />
      <p>There is no page at this address. Use the menu to go to a section of club administration.</p>
    </>
  );
}
