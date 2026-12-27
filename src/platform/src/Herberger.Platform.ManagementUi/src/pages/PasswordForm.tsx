import { useLayoutEffect, useRef, useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { api, UnconfirmedMutation } from '../api/client';
import { useNotify } from '../components/Notices';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';
import { useAction } from '../components/useAction';

const mismatchMessage = 'The passwords are different. Type the same password in both fields.';

interface PasswordFormProps {
  submitLabel: string;
  endpoint: string;
  successMessage: string;
  completionDetail?: string;
  unconfirmedMessage: string;
  requestAnotherLink: string;
  instructions?: string;
}

/** A new password with confirmation, used by invitation activation and account recovery. */
export function PasswordForm({
  submitLabel,
  endpoint,
  successMessage,
  completionDetail,
  unconfirmedMessage,
  requestAnotherLink,
  instructions,
}: PasswordFormProps) {
  const action = useAction({ audience: 'public' });
  const notify = useNotify('public');
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [mismatch, setMismatch] = useState(false);
  const dismissMismatch = useRef<ReturnType<typeof notify>>(undefined);
  const [outcome, setOutcome] = useState<'done' | 'unconfirmed' | null>(null);
  const form = useRef<HTMLFormElement>(null);
  const confirmationField = useRef<HTMLInputElement>(null);
  const continuation = useRef<HTMLAnchorElement>(null);
  const moveFocus = useRef(false);

  useLayoutEffect(() => {
    if (outcome !== null && moveFocus.current && document.activeElement === document.body) {
      continuation.current?.focus();
    }
  }, [outcome]);

  useLayoutEffect(() => {
    if (mismatch) confirmationField.current?.focus();
  }, [mismatch]);

  const clearMismatch = () => {
    setMismatch(false);
    dismissMismatch.current?.();
    dismissMismatch.current = undefined;
  };

  const finish = (result: NonNullable<typeof outcome>) => {
    moveFocus.current = form.current?.contains(document.activeElement) ?? false;
    setPassword('');
    setConfirmation('');
    setOutcome(result);
  };

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (action.pending) return;
    const differs = password !== confirmation;
    if (differs) {
      setMismatch(true);
      dismissMismatch.current = notify('error', mismatchMessage);
      if (mismatch) confirmationField.current?.focus();
      return;
    }
    const submitted = { password };
    void action.run(
      async () => {
        try {
          await api(endpoint, { method: 'POST', body: submitted });
        } catch (error) {
          if (!(error instanceof UnconfirmedMutation)) throw error;
          finish('unconfirmed');
          throw new UnconfirmedMutation(`${unconfirmedMessage} Try signing in before requesting another link.`);
        }
        finish('done');
        return successMessage;
      },
      { submitted },
    );
  };

  if (outcome !== null) {
    return (
      <p>
        {outcome === 'done' ? completionDetail && `${completionDetail} ` : `${unconfirmedMessage} `}
        <Link ref={continuation} to="/sign-in">
          {outcome === 'done' ? 'Sign in' : 'Try signing in'}
        </Link>{' '}
        {outcome === 'done'
          ? 'with your email address and the new password.'
          : `with the password you just submitted. If it doesn’t work, ${requestAnotherLink}`}
      </p>
    );
  }

  return (
    <form ref={form} onSubmit={submit} noValidate>
      {instructions !== undefined && <p>{instructions}</p>}
      <TextField
        label="New password"
        type="password"
        autoComplete="new-password"
        hint="Use at least 12 characters. A few unrelated words work well."
        value={password}
        onChange={(e) => {
          const value = e.target.value;
          action.editField('password', value);
          setPassword(value);
          if (mismatch && value === confirmation) clearMismatch();
        }}
        error={action.fieldErrors.get('password')}
        required
      />
      <TextField
        ref={confirmationField}
        label="Repeat the new password"
        type="password"
        autoComplete="new-password"
        value={confirmation}
        onChange={(e) => {
          const value = e.target.value;
          setConfirmation(value);
          if (mismatch && value === password) clearMismatch();
        }}
        error={mismatch ? mismatchMessage : undefined}
        required
      />
      <PendingButton
        type="submit"
        pending={action.pending}
        pendingLabel="Saving…"
        pendingAnnouncement="Saving your new password…"
      >
        {submitLabel}
      </PendingButton>
    </form>
  );
}
