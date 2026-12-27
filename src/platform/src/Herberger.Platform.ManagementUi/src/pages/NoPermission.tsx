import { PageTitle } from '../components/PageTitle';
import { SignOutButton } from '../components/SignOutButton';

/** Shown to a signed-in member without administrator access (User Story 2, scenario 4). */
export function NoPermission({ contact }: { contact: string | undefined }) {
  return (
    <>
      <PageTitle title="No permission" />
      <p>Your account doesn’t have administrator access, so you can’t use club administration.</p>
      <AdministratorContact contact={contact} />
      <p>To work with your teams, matches and videos, use the Herberger desktop app.</p>
      <SignOutButton />
    </>
  );
}

export function AdministratorContact({ contact }: { contact: string | undefined }) {
  return (
    <p>
      {contact === undefined
        ? 'Ask one of the club’s administrators if you need access.'
        : `Ask ${contact}, one of the club’s administrators, if you need access.`}
    </p>
  );
}
