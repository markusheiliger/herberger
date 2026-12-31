import { useCallback, useLayoutEffect, useRef, type MouseEvent, type ReactNode } from 'react';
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
  const loading = useRef(list.loading);
  // Remember the focused row control so a reload that replaces it can restore focus sensibly.
  const trackRowFocus = useCallback((table: HTMLTableElement | null) => {
    if (table === null) return;
    const focusIn = (event: FocusEvent) => {
      if (event.target instanceof HTMLElement) {
        rowFocus.current = event.target;
        if (loading.current) action.current = event.target;
      }
    };
    const focusOut = (event: FocusEvent) => {
      if (event.relatedTarget instanceof Node && !table.contains(event.relatedTarget)) {
        rowFocus.current = null;
      }
    };
    table.addEventListener('focusin', focusIn);
    table.addEventListener('focusout', focusOut);
    return () => {
      table.removeEventListener('focusin', focusIn);
      table.removeEventListener('focusout', focusOut);
    };
  }, []);
  useLayoutEffect(() => {
    loading.current = list.loading;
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

  const showTable = list.loading || list.items.length > 0;
  const error = list.error?.message;
  const message = list.loading
    ? 'Loading…'
    : error !== undefined
      ? ''
      : showTable
        ? `${list.items.length} shown`
        : empty;

  return (
    <div className={showTable ? 'table-wrap' : error !== undefined ? 'list-error' : undefined}>
      {showTable ? (
        <table ref={trackRowFocus}>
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
      ) : null}
      <p aria-live="polite" className="list-status" ref={status} tabIndex={-1}>
        {message}
      </p>
      {error === undefined ? null : <p role="alert">{error}</p>}
      {!showTable && error !== undefined ? (
        <button type="button" ref={retry} onClick={(event) => load(event, list.reload)}>
          Try again
        </button>
      ) : showTable && list.hasMore ? (
        <button type="button" onClick={(event) => load(event, list.loadMore)} aria-busy={list.loading}>
          {list.loading ? 'Loading…' : error === undefined ? 'Load more' : 'Retry next page'}
        </button>
      ) : null}
    </div>
  );
}
