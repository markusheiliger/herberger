import { useState, type FormEvent } from 'react';
import { api } from '../api/client';
import type { Me } from '../api/types';
import { PageTitle } from '../components/PageTitle';
import { PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { reconcileMutation } from '../operations/reconcileMutation';
import { useSession } from '../session';

/** The administrator's own notification setting (FR-038b). */
export function Settings() {
  const { state, update } = useSession();
  const me = state.kind === 'signed-in' ? state.me : null;
  const action = useAction();
  const [enabled, setEnabled] = useState(me?.notificationEmailsEnabled ?? true);

  if (me === null) {
    return null;
  }

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.pending) {
      return;
    }
    void action.run(async () => {
      const data = await reconcileMutation(
        async () => (await api<Me>('/me/notification-settings', { method: 'PATCH', body: { enabled } })).data,
        '/me',
        (current) => current.id === me.id && current.notificationEmailsEnabled === enabled,
      );
      update(data);
      return data.notificationEmailsEnabled
        ? 'You will receive notification emails.'
        : 'You will no longer receive notification emails.';
    });
  };

  return (
    <>
      <PageTitle title="Settings" />
      <p>
        Signed in as {me.displayName} ({me.email}).
      </p>
      <form onSubmit={submit}>
        <div className="checkbox">
          <input
            id="notification-emails"
            type="checkbox"
            aria-describedby="notification-hint"
            checked={enabled}
            onChange={(e) => setEnabled(e.target.checked)}
          />
          <label htmlFor="notification-emails">Send me notification emails</label>
        </div>
        <p id="notification-hint" className="hint">
          Notification emails tell you about finished or failed analyses and processing problems. Invitations and
          password resets are always sent.
        </p>
        <PendingButton type="submit" pending={action.pending} pendingLabel="Saving…">
          Save settings
        </PendingButton>
      </form>
    </>
  );
}
