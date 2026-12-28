import { useState, type FormEvent } from 'react';
import { ApiError } from '../api/client';
import { PendingButton } from '../components/PendingButton';
import { TextField } from '../components/TextField';

interface PasswordFormProps {
  submitLabel: string;
  pending: boolean;
  error: ApiError | null;
  onSubmit: (password: string) => void;
}

/** A new password with confirmation, used by invitation activation and account recovery. */
export function PasswordForm({ submitLabel, pending, error, onSubmit }: PasswordFormProps) {
  const [password, setPassword] = useState('');
  const [confirmation, setConfirmation] = useState('');
  const [mismatch, setMismatch] = useState(false);

  const submit = (event: FormEvent) => {
    event.preventDefault();
    if (pending) {
      return;
    }
    const differs = password !== confirmation;
    setMismatch(differs);
    if (!differs) {
      onSubmit(password);
    }
  };

  return (
    <form onSubmit={submit} noValidate>
      <TextField
        label="New password"
        type="password"
        autoComplete="new-password"
        hint="Use at least 12 characters. A few unrelated words work well."
        value={password}
        onChange={(e) => setPassword(e.target.value)}
        error={error?.fieldError('password')}
        required
      />
      <TextField
        label="Repeat the new password"
        type="password"
        autoComplete="new-password"
        value={confirmation}
        onChange={(e) => setConfirmation(e.target.value)}
        error={mismatch ? 'The passwords are different. Type the same password in both fields.' : undefined}
        required
      />
      <PendingButton type="submit" pending={pending} pendingLabel="Saving…">
        {submitLabel}
      </PendingButton>
    </form>
  );
}
