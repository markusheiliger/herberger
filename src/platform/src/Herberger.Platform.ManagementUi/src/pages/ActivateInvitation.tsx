import { useParams } from 'react-router';
import { PageTitle } from '../components/PageTitle';
import { PasswordForm } from './PasswordForm';

export function ActivateInvitation() {
  const { token = '' } = useParams();

  return (
    <>
      <PageTitle title="Activate your account" />
      <PasswordForm
        key={token}
        submitLabel="Activate account"
        endpoint={`/auth/invitations/${encodeURIComponent(token)}/activate`}
        instructions="Choose a password to accept the invitation."
        successMessage="Your account is active."
        unconfirmedMessage="We couldn’t confirm whether your account was activated."
        requestAnotherLink="ask a club administrator for a new invitation."
      />
    </>
  );
}
