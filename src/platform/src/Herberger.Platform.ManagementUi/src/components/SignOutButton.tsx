import { useSession } from '../session';
import { PendingButton } from './PendingButton';
import { useAction } from './useAction';

export function SignOutButton() {
  const { signOut } = useSession();
  const action = useAction({ audience: 'public' });
  return (
    <PendingButton
      type="button"
      pending={action.pending}
      pendingLabel="Signing out…"
      pendingAnnouncement="Signing out…"
      onClick={() =>
        void action.run(async () => {
          await signOut();
          return undefined;
        })
      }
    >
      Sign out
    </PendingButton>
  );
}
