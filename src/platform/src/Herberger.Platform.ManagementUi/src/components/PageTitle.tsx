import { useLayoutEffect, useRef } from 'react';

export const appName = 'Herberger club administration';

/** Gives each page one h1 and a meaningful document title. */
export function PageTitle({ title }: { title: string }) {
  const heading = useRef<HTMLHeadingElement>(null);
  useLayoutEffect(() => {
    document.title = `${title} – ${appName}`;
    heading.current?.focus();
  }, [title]);
  return (
    <h1 id="page-title" tabIndex={-1} ref={heading}>
      {title}
    </h1>
  );
}
