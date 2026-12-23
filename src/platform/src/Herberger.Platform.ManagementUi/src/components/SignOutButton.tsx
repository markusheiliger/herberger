import { useSession } from '../session';
import { PendingButton } from './PendingButton';
import { useAction } from './useAction';

export function SignOutButton() {
  const { signOut } = useSession();
  const action = useAction();

  return (
    <PendingButton
      type="button"
      pending={action.pending}
      pendingLabel="Signing out…"
      onClick={() =>
        void action.run(async () => {
          await signOut();
          return 'You signed out.';
        })
      }
    >
      {action.error === null ? 'Sign out' : 'Retry sign-out'}
    </PendingButton>
  );
}
