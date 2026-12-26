import { useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { boundedRequest } from '../api/boundedRequest';
import { api, isAccessDenial, isMutationAccessDenial, UnconfirmedMutation } from '../api/client';
import type { Me } from '../api/types';
import { AccessDeniedNotice } from '../components/AccessDeniedNotice';
import { PageTitle } from '../components/PageTitle';
import { PendingAnnouncement, PendingButton } from '../components/PendingButton';
import { useAction } from '../components/useAction';
import { useSession } from '../session';

function savedMessage(me: Me) {
  return me.notificationEmailsEnabled
    ? 'You will receive notification emails.'
    : 'You will no longer receive notification emails.';
}

const savingAnnouncement = 'Saving settings…';
const checkingLabel = 'Checking saved preference…';

/** The administrator's own notification setting (FR-038b). */
export function Settings() {
  const { state, beginPreferenceUpdate } = useSession();
  const me = state.kind === 'signed-in' ? state.me : null;
  const checkDenied = useRef(false);
  const action = useAction({
    inlineErrors: (error) => (checkDenied.current ? isAccessDenial(error) : isMutationAccessDenial(error)),
  });
  const [enabled, setEnabled] = useState(me?.notificationEmailsEnabled ?? true);
  const [unconfirmed, setUnconfirmed] = useState<boolean | null>(null);
  const [checkedPreference, setCheckedPreference] = useState<boolean | null>(null);
  const denial = (unconfirmed !== null ? isAccessDenial(action.error) : isMutationAccessDenial(action.error))
    ? action.error
    : null;
  const saveButton = useRef<HTMLButtonElement>(null);
  const checkButton = useRef<HTMLButtonElement>(null);
  const denialNotice = useRef<HTMLParagraphElement>(null);
  const removedCheck = useRef<HTMLButtonElement | null>(null);

  useLayoutEffect(() => {
    if (action.pending || (unconfirmed !== null && denial === null) || removedCheck.current === null) return;
    const check = removedCheck.current;
    removedCheck.current = null;
    if (!check.isConnected && document.activeElement === document.body) {
      (denialNotice.current ?? saveButton.current)?.focus();
    }
  }, [action.pending, denial, unconfirmed]);

  if (me === null) {
    return null;
  }

  const check = async (submitted: boolean, preferenceUpdate: ReturnType<typeof beginPreferenceUpdate>) => {
    if (!preferenceUpdate.isCurrent()) return;
    checkDenied.current = false;
    setCheckedPreference(null);
    let data: Me;
    try {
      ({ data } = await boundedRequest<Me>('/me', new AbortController()));
    } catch (error) {
      if (!preferenceUpdate.isCurrent()) return;
      if (isAccessDenial(error)) {
        checkDenied.current = true;
        const focused = document.activeElement;
        if (focused === checkButton.current) removedCheck.current = checkButton.current;
        if (focused === saveButton.current) removedCheck.current = saveButton.current;
        throw error;
      }
      throw new UnconfirmedMutation('The saved preference could not be checked. Check your connection and try again.');
    }
    if (!preferenceUpdate.isCurrent()) return;
    if (!preferenceUpdate.apply(data)) {
      throw new UnconfirmedMutation('The session has changed. Reload Settings before checking the saved preference.');
    }
    if (data.notificationEmailsEnabled !== submitted) {
      setCheckedPreference(data.notificationEmailsEnabled);
      throw new UnconfirmedMutation(
        'The saved preference does not match your submission. Check again or use the checked preference as the starting point for another save.',
      );
    }
    if (document.activeElement === checkButton.current) removedCheck.current = checkButton.current;
    setUnconfirmed(null);
    return savedMessage(data);
  };

  const acceptCheckedPreference = () => {
    if (checkedPreference === null || action.pending || denial !== null) return;
    saveButton.current?.focus();
    setUnconfirmed(null);
    setCheckedPreference(null);
    void action.run(() =>
      Promise.resolve('Using the checked preference as the starting point. Your draft is unchanged.'),
    );
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.pending || unconfirmed !== null || denial !== null) return;
    const submitted = enabled;
    const preferenceUpdate = beginPreferenceUpdate();
    if (!preferenceUpdate.isCurrent()) return;
    checkDenied.current = false;
    void action.run(async () => {
      let data: Me;
      try {
        ({ data } = await api<Me>('/me/notification-settings', { method: 'PATCH', body: { enabled: submitted } }));
      } catch (error) {
        if (!preferenceUpdate.isCurrent()) return;
        if (!(error instanceof UnconfirmedMutation)) {
          if (isMutationAccessDenial(error) && document.activeElement === saveButton.current) {
            removedCheck.current = saveButton.current;
          }
          throw error;
        }
        setUnconfirmed(submitted);
        return check(submitted, preferenceUpdate);
      }
      if (!preferenceUpdate.isCurrent()) return;
      if (!preferenceUpdate.apply(data)) {
        throw new UnconfirmedMutation('The session has changed. Reload Settings before saving the preference.');
      }
      return savedMessage(data);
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
        <p>Last confirmed preference: {me.notificationEmailsEnabled ? 'On' : 'Off'}.</p>
        {denial !== null ? (
          <AccessDeniedNotice
            ref={denialNotice}
            error={denial}
            resource="the saved preference"
            context={unconfirmed === null ? 'Saving the preference was denied.' : 'The save could not be confirmed.'}
          />
        ) : (
          <PendingButton
            ref={saveButton}
            type="submit"
            pending={action.pending && unconfirmed === null}
            pendingLabel="Saving…"
            aria-disabled={unconfirmed !== null}
          >
            Save settings
          </PendingButton>
        )}
        {unconfirmed !== null && (
          <>
            <p>Submitted preference: {unconfirmed ? 'On' : 'Off'} (not yet confirmed).</p>
            {denial === null && (
              <PendingButton
                ref={checkButton}
                type="button"
                pending={action.pending}
                pendingLabel={checkingLabel}
                onClick={() => {
                  const preferenceUpdate = beginPreferenceUpdate();
                  void action.run(() => check(unconfirmed, preferenceUpdate));
                }}
              >
                Check saved preference
              </PendingButton>
            )}
            {denial === null && checkedPreference !== null && (
              <button type="button" onClick={acceptCheckedPreference}>
                Use checked preference ({checkedPreference ? 'On' : 'Off'})
              </button>
            )}
          </>
        )}
        <PendingAnnouncement
          message={action.pending ? (unconfirmed === null ? savingAnnouncement : checkingLabel) : ''}
        />
      </form>
    </>
  );
}
