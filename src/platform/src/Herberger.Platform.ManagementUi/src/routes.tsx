import { useLayoutEffect, type ReactNode } from 'react';
import { Link, Navigate, Route, Routes, useLocation } from 'react-router';
import { useNotify } from './components/Notices';
import { PageTitle } from './components/PageTitle';
import { SessionCheckUnavailable } from './components/SessionCheckUnavailable';
import { useAction } from './components/useAction';
import { AccessDenials } from './pages/AccessDenials';
import { Analyses } from './pages/Analyses';
import { AnalysisDetails } from './pages/AnalysisDetails';
import { ActivateInvitation } from './pages/ActivateInvitation';
import { EmailDeliveries } from './pages/EmailDeliveries';
import { Media } from './pages/Media';
import { Members } from './pages/Members';
import { AdministratorContact, NoPermission } from './pages/NoPermission';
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
  const notify = useNotify('public');
  const signedOut = state.kind === 'signed-out' && state.confirmed === true;
  const stillSignedIn = (state.kind === 'signed-in' || state.kind === 'no-permission') && state.signOutFailed === true;

  // Publish the result before the destination page is painted.
  useLayoutEffect(() => {
    if (signedOut && pathname === '/sign-in') {
      notify('success', 'You are signed out.');
      acknowledgeSignOut();
    } else if (stillSignedIn) {
      notify('error', 'You are still signed in. Try signing out again.');
      acknowledgeSignOut();
    }
  }, [signedOut, stillSignedIn, pathname, notify, acknowledgeSignOut]);

  if (signedOut && pathname !== '/sign-in') {
    return <Navigate to="/sign-in" replace state={{ focusHeading: true }} />;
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
        path="/analyses/:id"
        element={
          <RequireAdministrator>
            <AnalysisDetails />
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
      return <SessionUnavailable duringSignOut={state.duringSignOut === true} />;
    case 'no-permission':
      return <NoPermission contact={state.contact} />;
    default:
      return children;
  }
}

function SessionUnavailable({ duringSignOut, showTitle }: { duringSignOut: boolean; showTitle?: boolean }) {
  const { refresh } = useSession();
  const retry = useAction({ audience: 'public' });
  return (
    <SessionCheckUnavailable
      pending={retry.pending}
      duringSignOut={duringSignOut}
      showTitle={showTitle ?? true}
      onRetry={() =>
        void retry.run(async () => {
          await refresh();
          return undefined;
        })
      }
    />
  );
}

function NotFound() {
  const { state } = useSession();
  return (
    <>
      <PageTitle title="Page not found" />
      <p>There is no page at this address.</p>
      <div role="status" aria-atomic="true">
        {state.kind === 'loading' && <p>Checking session…</p>}
        {state.kind === 'signed-in' && <p>Use the menu to go to a section of club administration.</p>}
        {state.kind === 'signed-out' && <p>Sign in to use club administration.</p>}
        {state.kind === 'no-permission' && (
          <>
            <p>Your account doesn’t have administrator access, so you can’t use club administration.</p>
            <AdministratorContact contact={state.contact} />
          </>
        )}
      </div>
      {state.kind === 'signed-out' && (
        <Link className="standalone-link" to="/sign-in">
          Sign in
        </Link>
      )}
      {state.kind === 'unavailable' && (
        <SessionUnavailable duringSignOut={state.duringSignOut === true} showTitle={false} />
      )}
    </>
  );
}
