import { useEffect } from 'react';

export const appName = 'Herberger club administration';

/** Gives each page one h1 and a meaningful document title. */
export function PageTitle({ title }: { title: string }) {
  useEffect(() => {
    document.title = `${title} – ${appName}`;
    document.getElementById('page-title')?.focus();
  }, [title]);
  return (
    <h1 id="page-title" tabIndex={-1}>
      {title}
    </h1>
  );
}
