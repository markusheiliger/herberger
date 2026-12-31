import { useLayoutEffect, useRef, type MouseEvent, type ReactNode } from 'react';
import type { PagedList } from './usePagedList';

export interface Column<T> {
  header: string;
  cell: (item: T) => ReactNode;
}

interface DataTableProps<T> {
  caption: string;
  columns: Column<T>[];
  list: PagedList<T>;
  rowKey: (item: T) => string;
  empty: string;
}

/** An accessible table of one paged list, with "Load more" and an empty state that says what to do. */
export function DataTable<T>({ caption, columns, list, rowKey, empty }: DataTableProps<T>) {
  const rowFocus = useRef<HTMLElement>(null);
  const action = useRef<HTMLElement>(null);
  const retry = useRef<HTMLButtonElement>(null);
  const status = useRef<HTMLParagraphElement>(null);
  useLayoutEffect(() => {
    if (list.loading) {
      action.current ??= rowFocus.current;
      return;
    }
    if (action.current === null) return;
    if (!action.current.isConnected && document.activeElement === document.body) {
      (retry.current ?? status.current)?.focus();
    }
    action.current = null;
  }, [list.loading]);

  const load = (event: MouseEvent<HTMLButtonElement>, fetchPage: () => void) => {
    if (event.currentTarget === document.activeElement) action.current = event.currentTarget;
    fetchPage();
  };

  if (list.error !== null && list.items.length === 0) {
    return (
      <div className="list-error">
        <p aria-live="assertive">{list.error.message}</p>
        <button type="button" ref={retry} onClick={(event) => load(event, list.reload)}>
          Try again
        </button>
      </div>
    );
  }

  if (!list.loading && list.items.length === 0) {
    return (
      <p className="empty" ref={status} tabIndex={-1}>
        {empty}
      </p>
    );
  }

  return (
    <div className="table-wrap">
      <table
        onFocus={(event) => {
          if (event.target instanceof HTMLElement) {
            rowFocus.current = event.target;
            if (list.loading) action.current = event.target;
          }
        }}
        onBlur={(event) => {
          if (event.relatedTarget !== null && !event.currentTarget.contains(event.relatedTarget)) {
            rowFocus.current = null;
          }
        }}
      >
        <caption>{caption}</caption>
        <thead>
          <tr>
            {columns.map((column) => (
              <th key={column.header} scope="col">
                {column.header}
              </th>
            ))}
          </tr>
        </thead>
        <tbody>
          {list.items.map((item) => (
            <tr key={rowKey(item)}>
              {columns.map((column) => (
                <td key={column.header}>{column.cell(item)}</td>
              ))}
            </tr>
          ))}
        </tbody>
      </table>
      <p aria-live="polite" className="list-status" ref={status} tabIndex={-1}>
        {list.loading ? 'Loading…' : list.error === null ? `${list.items.length} shown` : ''}
      </p>
      {list.error === null ? null : <p aria-live="assertive">{list.error.message}</p>}
      {list.hasMore ? (
        <button type="button" onClick={(event) => load(event, list.loadMore)} aria-busy={list.loading}>
          {list.loading ? 'Loading…' : list.error === null ? 'Load more' : 'Retry next page'}
        </button>
      ) : null}
    </div>
  );
}
