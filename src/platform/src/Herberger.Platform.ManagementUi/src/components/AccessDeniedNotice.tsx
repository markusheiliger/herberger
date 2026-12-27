import type { Ref } from 'react';
import { Link } from 'react-router';
import type { ApiError } from '../api/client';
import { ModalFeedback } from './Notices';

function permissionGuidance(error: ApiError, resource: string): string {
  const contact =
    error.problem.contact === undefined
      ? 'one of the club’s administrators'
      : `${error.problem.contact}, one of the club’s administrators,`;
  return `You don’t have permission to view ${resource}. Ask ${contact} if you need access.`;
}

export function AccessDeniedNotice({
  error,
  resource,
  context,
  modalLabel,
  ref,
}: {
  error: ApiError;
  resource: string;
  context?: string | undefined;
  modalLabel?: string;
  ref?: Ref<HTMLParagraphElement>;
}) {
  const guidance =
    error.status === 401
      ? `Your session is no longer valid. Sign in again to view ${resource}.`
      : permissionGuidance(error, resource);
  return (
    <>
      <p ref={ref} role="alert" tabIndex={-1}>
        {context === undefined ? null : `${context} `}
        {error.status === 401 ? (
          <>
            Your session is no longer valid.{' '}
            <Link to="/sign-in" reloadDocument>
              Sign in again
            </Link>{' '}
            to view {resource}.
          </>
        ) : (
          guidance
        )}
      </p>
      <ModalFeedback>
        <p role="alert">
          {modalLabel === undefined ? null : `${modalLabel}: `}
          {context === undefined ? null : `${context} `}
          {guidance}
        </p>
      </ModalFeedback>
    </>
  );
}
