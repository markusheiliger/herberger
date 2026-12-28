import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { useSession } from '../session';

/** Shown to a signed-in member without administrator access (User Story 2, scenario 4). */
export function NoPermission({ contact }: { contact: string | undefined }) {
  const { signOut } = useSession();
  const action = useAction();
  return (
    <>
      <PageTitle title="No permission" />
      <p>Your account doesn’t have administrator access, so you can’t use club administration.</p>
      <p>
        {contact === undefined
          ? 'Ask one of the club’s administrators if you need access.'
          : `Ask ${contact}, one of the club’s administrators, if you need access.`}
      </p>
      <p>To work with your teams, matches and videos, use the Herberger desktop app.</p>
      <PendingButton
        type="button"
        pending={action.pending}
        pendingLabel="Signing out…"
        onClick={() =>
          void action.run(async () => {
            await signOut();
            return 'You are signed out.';
          })
        }
      >
        Sign out
      </PendingButton>
    </>
  );
}
