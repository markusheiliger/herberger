import { useEffect, type Ref } from 'react';

export const appName = 'Herberger club administration';

/** Gives each page one h1 and a meaningful document title. */
export function PageTitle({ title, ref }: { title: string; ref?: Ref<HTMLHeadingElement> }) {
  useEffect(() => {
    document.title = `${title} – ${appName}`;
  }, [title]);
  return (
    <h1 id="page-title" ref={ref} tabIndex={-1}>
      {title}
    </h1>
  );
}
