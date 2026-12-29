import type { ReactNode } from 'react';
import { Link, Navigate, Outlet, Route, Routes, useLocation } from 'react-router';
import { SignOutResult } from './AppShell';
import { PageTitle } from './components/PageTitle';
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
  return (
    <Routes>
      <Route path="/sign-in" element={<SignIn />} />
      <Route element={<PublicPage />}>
        <Route path="/invitations/:token" element={<ActivateInvitation />} />
        <Route path="/recovery" element={<Recovery />} />
        <Route path="/recovery/:token" element={<Recovery />} />
        <Route path="*" element={<NotFound />} />
      </Route>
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
    </Routes>
  );
}

function PublicPage() {
  return (
    <>
      <SignOutResult />
      <Outlet />
    </>
  );
}

function RequireAdministrator({ children }: { children: ReactNode }) {
  const { state, refresh } = useSession();
  const location = useLocation();
  switch (state.kind) {
    case 'loading':
      return (
        <p aria-live="polite" data-operation-state="pending">
          Checking your session…
        </p>
      );
    case 'signed-out':
      return <Navigate to="/sign-in" replace state={{ returnTo: location.pathname }} />;
    case 'error':
      return (
        <>
          <PageTitle title="Check your session" />
          <p role="alert">{state.message}</p>
          <button type="button" onClick={() => void refresh()}>
            Check again
          </button>
        </>
      );
    case 'no-permission':
      return <NoPermission contact={state.contact} />;
    default:
      return children;
  }
}

function NotFound() {
  return (
    <>
      <PageTitle title="Page not found" />
      <p>There is no page at this address.</p>
      <Link to="/members">Back to club administration</Link>
    </>
  );
}
