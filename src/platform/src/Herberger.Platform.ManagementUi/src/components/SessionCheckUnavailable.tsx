import { PageTitle } from './PageTitle';
import { PendingButton } from './PendingButton';

export function SessionCheckUnavailable({
  pending,
  duringSignOut = false,
  showTitle = true,
  onRetry,
}: {
  pending: boolean;
  duringSignOut?: boolean;
  showTitle?: boolean;
  onRetry: () => void;
}) {
  return (
    <>
      {showTitle && <PageTitle title="Session unavailable" />}
      <div role="alert">
        {!pending && (
          <p>
            {duringSignOut
              ? 'Sign-out could not be confirmed. Check your connection and retry the session check.'
              : 'We couldn’t check your session. Check your connection and try again.'}
          </p>
        )}
      </div>
      <PendingButton
        type="button"
        pending={pending}
        pendingLabel="Checking session…"
        pendingAnnouncement="Checking session…"
        onClick={onRetry}
      >
        Try again
      </PendingButton>
    </>
  );
}
