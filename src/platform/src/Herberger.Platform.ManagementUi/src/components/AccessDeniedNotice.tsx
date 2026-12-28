import { useEffect, useState, type Ref } from 'react';
import { flushSync } from 'react-dom';
import { Link } from 'react-router';
import type { ApiError } from '../api/client';
import { ModalErrorFeedback } from './Notices';

function permissionGuidance(error: ApiError, resource: string): string {
  const contact =
    error.problem.contact === undefined
      ? 'one of the club’s administrators'
      : `${error.problem.contact}, one of the club’s administrators,`;
  return `You don’t have permission to view ${resource}. Ask ${contact} if you need access.`;
}

function SignInAgainGuidance({ resource }: { resource: string }) {
  const [checking, setChecking] = useState(false);

  useEffect(() => {
    const reset = (event: PageTransitionEvent) => {
      if (event.persisted) setChecking(false);
    };
    window.addEventListener('pageshow', reset);
    return () => window.removeEventListener('pageshow', reset);
  }, []);

  return (
    <>
      Your session is no longer valid.{' '}
      <Link
        to="/sign-in"
        reloadDocument
        onClick={(event) => {
          if (
            event.defaultPrevented ||
            event.button !== 0 ||
            event.altKey ||
            event.ctrlKey ||
            event.metaKey ||
            event.shiftKey
          ) {
            return;
          }
          // Commit feedback before the browser starts loading the replacement document.
          flushSync(() => setChecking(true));
        }}
      >
        Sign in again
      </Link>{' '}
      to view {resource}.{checking && <span role="status"> Checking session…</span>}
    </>
  );
}

export function AccessDeniedNotice({
  error,
  resource,
  context,
  ref,
}: {
  error: ApiError;
  resource: string;
  context?: string | undefined;
  ref?: Ref<HTMLParagraphElement>;
}) {
  const guidance = (
    <>
      {context === undefined ? null : `${context} `}
      {error.status === 401 ? <SignInAgainGuidance resource={resource} /> : permissionGuidance(error, resource)}
    </>
  );
  return (
    <>
      <p ref={ref} role="alert" tabIndex={-1}>
        {guidance}
      </p>
      <ModalErrorFeedback occurrence={error}>
        <p>{guidance}</p>
      </ModalErrorFeedback>
    </>
  );
}
