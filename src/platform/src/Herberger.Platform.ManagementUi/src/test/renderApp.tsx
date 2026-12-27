import { render, within } from '@testing-library/react';
import { MemoryRouter } from 'react-router';
import { expect } from 'vitest';
import { App } from '../App';

export function renderApp(path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <App />
    </MemoryRouter>,
  );
}

export function expectModalDenial(dialog: HTMLElement, message: RegExp) {
  const notice = within(dialog).getByText(message, { selector: 'p' });
  expect(notice.closest('[aria-live="assertive"]')).not.toBeNull();
  expect(notice.closest('[role="alert"]')).toBeNull();
  return within(notice);
}

export function expectModalFailure(dialog: HTMLElement, message: RegExp, fresh: boolean) {
  const notice = within(dialog).getByText(message);
  expect(notice).toBeVisible();
  expect(notice.closest('[aria-live="assertive"]') !== null).toBe(fresh);
  return notice;
}
