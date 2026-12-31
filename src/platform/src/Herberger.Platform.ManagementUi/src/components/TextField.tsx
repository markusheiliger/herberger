import { useId, type ComponentPropsWithRef } from 'react';

interface TextFieldProps extends Omit<ComponentPropsWithRef<'input'>, 'id'> {
  label: string;
  error?: string | undefined;
  announceError?: boolean;
  hint?: string;
}

/** A labelled input whose error is tied to the field and announced (docs/ux-conventions.md § Accessibility). */
export function TextField({ label, error, announceError, hint, ...input }: TextFieldProps) {
  const id = useId();
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const describedBy = [hint === undefined ? null : hintId, error === undefined ? null : errorId]
    .filter(Boolean)
    .join(' ');
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {hint === undefined ? null : (
        <p id={hintId} className="hint">
          {hint}
        </p>
      )}
      <input {...input} id={id} aria-invalid={error !== undefined} aria-describedby={describedBy || undefined} />
      {error === undefined && !announceError ? null : (
        <p
          id={errorId}
          className={error === undefined ? 'notice' : 'field-error'}
          role={announceError ? 'alert' : undefined}
          aria-live={announceError ? 'assertive' : undefined}
        >
          {error}
        </p>
      )}
    </div>
  );
}
